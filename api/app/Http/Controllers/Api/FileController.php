<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\CaseFile;
use App\Models\Document;
use App\Models\Draft;
use App\Models\OpenSession;
use App\Models\Version;
use App\Services\CaseService;
use App\Services\FilingService;
use App\Support\Audit;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\Rule;

class FileController extends Controller
{
    private const SHA256 = ['required', 'string', 'regex:/^[0-9a-f]{64}$/'];

    public function __construct(private readonly FilingService $filing) {}

    /**
     * Newest first. `path` finds one file by its place in the vault. `search` also looks in changelogs (V12).
     * `list` is the user's own recent files or favourites (S1).
     */
    public function index(Request $request)
    {
        $data = $request->validate([
            'path' => ['nullable', 'string', 'max:400'],
            'search' => ['nullable', 'string', 'max:100'],
            'status' => ['nullable', Rule::in([Document::ACTIVE, Document::MISSING])],
            'list' => ['nullable', Rule::in(['recent', 'favourites'])],
            'department_id' => ['nullable', 'integer'],
            'document_type_id' => ['nullable', 'integer'],
            'from' => ['nullable', 'date_format:Y-m-d'],
            'to' => ['nullable', 'date_format:Y-m-d'],
        ]);
        $userId = $request->user()->id;

        $query = Document::query()
            ->with(['openSessions' => fn ($q) => $q->active()->with('user')])
            ->withExists(['favouritedBy as is_favourite' => fn ($q) => $q->whereKey($userId)])
            ->whereNotIn('status', [Document::RESERVED, Document::EXPIRED])
            ->when($data['status'] ?? null, fn ($q, $status) => $q->where('status', $status))
            ->when($data['path'] ?? null, fn ($q, $path) => $q->whereRaw('lower(relative_path) = ?', [mb_strtolower($path)]))
            ->when($data['document_type_id'] ?? null, fn ($q, $id) => $q->where('document_type_id', $id))
            ->when($data['department_id'] ?? null, fn ($q, $id) => $q->whereHas('type', fn ($q) => $q->where('department_id', $id)))
            ->when($data['from'] ?? null, fn ($q, $date) => $q->whereDate('doc_date', '>=', $date))
            ->when($data['to'] ?? null, fn ($q, $date) => $q->whereDate('doc_date', '<=', $date))
            ->when($data['search'] ?? null, function ($q, $text) {
                foreach (preg_split('/\s+/', trim($text)) as $word) {
                    // "!" as the escape character works the same in MySQL and SQLite.
                    $like = '%'.str_replace(['!', '%', '_'], ['!!', '!%', '!_'], $word).'%';
                    $q->where(fn ($q) => $q->whereRaw("relative_path like ? escape '!'", [$like])
                        ->orWhereRaw("subject like ? escape '!'", [$like])
                        ->orWhereHas('cases', fn ($q) => $q->where(fn ($q) => $q->whereRaw("title like ? escape '!'", [$like])
                            ->orWhereRaw("short_code like ? escape '!'", [$like])->orWhereRaw("reference_no like ? escape '!'", [$like])))
                        ->orWhereHas('versions', fn ($q) => $q->where('status', Version::STORED)->whereRaw("changelog like ? escape '!'", [$like])));
                }
            });

        match ($data['list'] ?? null) {
            'favourites' => $query->whereHas('favouritedBy', fn ($q) => $q->whereKey($userId)),
            // Files this user opened in Excel, filed, or made a version of.
            'recent' => $query
                ->addSelect(['used_at' => fn ($q) => $q->selectRaw('max(used_at)')->fromSub(
                    OpenSession::selectRaw('file_id, opened_at as used_at')->where('user_id', $userId)
                        ->unionAll(Version::selectRaw('file_id, stored_at as used_at')->where('created_by', $userId)->where('status', Version::STORED)),
                    'used')->whereColumn('used.file_id', 'files.id')])
                ->where(fn ($q) => $q
                    ->whereHas('openSessions', fn ($q) => $q->where('user_id', $userId))
                    ->orWhereHas('versions', fn ($q) => $q->where('created_by', $userId)->where('status', Version::STORED)))
                ->orderByDesc('used_at'),
            default => null,
        };

        return $query->latest('id')->paginate(50)->through(fn (Document $f) => $f->summary() + [
            'is_favourite' => (bool) $f->is_favourite,
            'open_by' => $f->openSessions->pluck('user.name')->unique()->values(),
        ]);
    }

    public function favourite(Request $request, Document $file): JsonResponse
    {
        $data = $request->validate(['favourite' => ['required', 'boolean']]);
        $data['favourite']
            ? $request->user()->favourites()->syncWithoutDetaching([$file->id => ['created_at' => now()]])
            : $request->user()->favourites()->detach($file->id);

        return response()->json(null, 204);
    }

    /** Reserves the name, the folder and version 1. */
    public function store(Request $request): JsonResponse
    {
        $request->merge(['extension' => strtolower(ltrim((string) $request->input('extension'), '.'))]);
        $data = $request->validate([
            'request_key' => ['required', 'uuid'],
            'document_type_id' => ['required', 'integer', 'exists:document_types,id'],
            'doc_date' => ['required', 'date_format:Y-m-d'],
            'subject' => ['required_without:case', 'nullable', 'string', 'max:200'],
            'extension' => ['required', Rule::in(config('vault.extensions'))],
            'case' => ['nullable', 'array'],
            'case.label' => ['required_with:case', Rule::in(CaseFile::LABELS)],
            'case.case_id' => ['nullable', 'integer', 'exists:cases,id'],
            'case.round_id' => ['nullable', 'integer'],
            'case.hearing_id' => ['nullable', 'integer', 'prohibits:case.round_id'],
            'case.order_id' => ['nullable', 'integer'], // the order whose own file this is
            'case.annex_of' => ['nullable', 'integer', Rule::prohibitedIf(! $request->input('case.round_id') && ! $request->input('case.hearing_id'))], // the reply or notice this file is an annex to
            'case.new_case' => ['nullable', 'array'],
            'case.new_round' => ['nullable', 'array'],
            ...($request->input('case.new_case') ? $this->nested('case.new_case', CaseController::DETAILS) : ['case.case_id' => ['required_with:case', 'integer', 'exists:cases,id']]),
            ...($request->input('case.new_round') ? $this->nested('case.new_round', CaseController::ROUND) : []),
        ]);
        abort_if(isset($data['case']) && ! $request->user()->allows('cases.manage'), 403, 'Your role does not allow changing cases. Ask an admin.');
        $file = $this->filing->reserveFile($data, $request->user()->id);

        return response()->json([
            'file' => $file->summary(),
            'version' => $file->versions()->where('version_no', 1)->firstOrFail()->summary(),
        ], $file->wasRecentlyCreated ? 201 : 200);
    }

    /**  array<string, mixed> */
    private function nested(string $prefix, array $rules): array
    {
        return collect($rules)->mapWithKeys(fn ($rule, $key) => ["{$prefix}.{$key}" => $rule])->all();
    }

    /** Marks the current version as Final, or takes the mark away (C1). */
    public function final(Request $request, Document $file, CaseService $cases): array
    {
        $final = $request->validate(['final' => ['required', 'boolean']])['final'];

        return DB::transaction(function () use ($request, $file, $cases, $final) {
            $file = Document::whereKey($file->id)->lockForUpdate()->firstOrFail();
            abort_if($file->current_version === 0, 422, 'This file is not stored yet.');
            $cases->setFinal($file, $final, $request->user()->id);

            return $file->summary();
        });
    }

    public function versions(Document $file): Collection
    {
        return $file->versions()->with('creator')->where('status', Version::STORED)->orderByDesc('version_no')->get()->map->summary();
    }

    /** Reserves the next version number. */
    public function storeVersion(Request $request, Document $file): JsonResponse
    {
        $data = $request->validate([
            'request_key' => ['required', 'uuid'],
            'sha256' => self::SHA256,
            'draft_id' => ['nullable', 'integer'],
            'edited_here' => ['sometimes', 'boolean'],
        ]);
        $version = $this->filing->reserveVersion($file, $data, $request->user()->id, $request->attributes->get('device'));

        return response()->json($version->summary(), $version->wasRecentlyCreated ? 201 : 200);
    }

    public function restore(Request $request, Document $file): JsonResponse
    {
        $data = $request->validate(['request_key' => ['required', 'uuid'], 'version_no' => ['required', 'integer', 'min:1']]);
        $version = $this->filing->reserveRestore($file, $data['request_key'], $data['version_no'], $request->user()->id, $request->attributes->get('device'));

        return response()->json($version->summary(), $version->wasRecentlyCreated ? 201 : 200);
    }

    public function confirm(Request $request, Version $version): array
    {
        $data = $request->validate(['sha256' => self::SHA256, 'size' => ['required', 'integer', 'min:0']]);

        return $this->filing->confirm($version, $data['sha256'], (int) $data['size'])->summary();
    }

    /** Adds or corrects a changelog (V12). The earlier text stays in the audit log. */
    public function updateVersion(Request $request, Version $version): array
    {
        $data = $request->validate(['changelog' => ['required', 'string', 'max:1000']]);
        DB::transaction(function () use ($request, $version, $data) {
            $before = $version->changelog;
            if ($before === $data['changelog']) {
                return;
            }
            $version->update(['changelog' => $data['changelog'], 'changelog_by' => $request->user()->id, 'changelog_at' => now()]);
            Audit::log('version.changelog', ($before === null ? 'Added' : 'Changed')." the changelog of version {$version->version_no}",
                $version, ['from' => $before, 'to' => $data['changelog']]);
        });

        return $version->summary();
    }

    public function startDraft(Request $request, Document $file): JsonResponse
    {
        $data = $request->validate(['request_key' => ['required', 'uuid'], 'based_on' => ['required', 'integer', 'min:1']]);
        $draft = $this->filing->startDraft($file, $data['request_key'], $data['based_on'], $request->user()->id, $request->attributes->get('device'));

        return response()->json($draft->summary(), $draft->wasRecentlyCreated ? 201 : 200);
    }

    /** Only discarding is done here. A draft is finished when its version is confirmed. */
    public function updateDraft(Request $request, Draft $draft): array
    {
        $request->validate(['status' => ['required', Rule::in([Draft::DISCARDED])]]);
        abort_unless($draft->user_id === $request->user()->id || $request->user()->isAdmin(), 403, 'This is not your draft.');
        DB::transaction(function () use ($draft) {
            $draft = Draft::whereKey($draft->id)->lockForUpdate()->firstOrFail();
            if ($draft->status === Draft::OPEN) {
                Audit::update($draft, ['status' => Draft::DISCARDED], 'draft.discarded', "Discarded a draft from version {$draft->based_on}");
            }
        });

        return $draft->refresh()->summary();
    }

    /** A PC noticed that a main file is gone, or back. */
    public function presence(Request $request): JsonResponse
    {
        $data = $request->validate(['path' => ['required', 'string', 'max:400'], 'missing' => ['required', 'boolean']]);
        [$from, $to] = $data['missing'] ? [Document::ACTIVE, Document::MISSING] : [Document::MISSING, Document::ACTIVE];
        DB::transaction(function () use ($data, $from, $to) {
            $file = Document::whereRaw('lower(relative_path) = ?', [mb_strtolower($data['path'])])->lockForUpdate()->first();
            if ($file?->status === $from) {
                Audit::update($file, ['status' => $to], "file.{$to}", ($data['missing'] ? 'Missing: ' : 'Found again: ').$file->relative_path);
            }
        });

        return response()->json(null, 204);
    }
}
