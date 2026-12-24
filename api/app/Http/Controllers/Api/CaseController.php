<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\Annex;
use App\Models\CaseFile;
use App\Models\CaseRecord;
use App\Models\CaseRound;
use App\Models\Document;
use App\Models\Version;
use App\Services\CaseService;
use App\Support\Audit;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\Rule;

class CaseController extends Controller
{
    public const DETAILS = [
        'title' => ['required', 'string', 'max:200'],
        'short_code' => ['required', 'string', 'max:30'],
        'authority' => ['nullable', 'string', 'max:100'],
        'tax_type' => ['nullable', 'string', 'max:100'],
        'tax_period' => ['nullable', 'string', 'max:100'],
        'reference_no' => ['nullable', 'string', 'max:100'],
        'owner_id' => ['nullable', 'integer', 'exists:users,id'],
    ];

    public const ROUND = [
        'notice_no' => ['nullable', 'string', 'max:100'],
        'received_on' => ['required', 'date_format:Y-m-d'],
        'due_on' => ['required', 'date_format:Y-m-d'],
        'assigned_to' => ['nullable', 'integer', 'exists:users,id'],
    ];

    public function __construct(private readonly CaseService $cases) {}

    /** Finds cases by title, code, authority, tax type, period, reference or notice number (T1). */
    public function index(Request $request): Collection
    {
        $data = $request->validate(['search' => ['nullable', 'string', 'max:100'], 'open' => ['nullable', 'boolean']]);

        return CaseRecord::with('rounds', 'dueDates', 'owner')
            ->when($data['open'] ?? false, fn ($q) => $q->whereNull('closed_at'))
            ->when($data['search'] ?? null, function ($q, $text) {
                foreach (preg_split('/\s+/', trim($text)) as $word) {
                    $like = '%'.str_replace(['!', '%', '_'], ['!!', '!%', '!_'], $word).'%';
                    $q->where(function ($q) use ($like) {
                        foreach (['title', 'short_code', 'authority', 'tax_type', 'tax_period', 'reference_no'] as $column) {
                            $q->orWhereRaw("{$column} like ? escape '!'", [$like]);
                        }
                        $q->orWhereHas('rounds', fn ($q) => $q->whereRaw("notice_no like ? escape '!'", [$like]));
                    });
                }
            })
            ->latest('id')->limit(100)->get()->map->summary();
    }

    /** Everything the case screen shows, newest round first (T3). */
    public function show(CaseRecord $case): array
    {
        $case->load(['owner', 'rounds.annexes.file', 'rounds.annexes.submittedVersion.creator', 'rounds.replyVersion.creator', 'links.file', 'dueDates.person', 'dueDates.case', 'dueDates.file']);
        $file = fn (CaseFile $l) => ['link_id' => $l->id, 'label' => $l->label, 'file' => $l->file->summary()];

        return $case->summary() + [
            'files' => $case->links->whereNull('round_id')->map($file)->values(),
            'due_dates' => $case->dueDates->map->summary(),
            'round_details' => $case->rounds->map(fn (CaseRound $r) => [
                'id' => $r->id,
                'round_no' => $r->round_no,
                'notice_no' => $r->notice_no,
                'received_on' => substr((string) $r->received_on, 0, 10),
                'submitted_on' => $r->submitted_on ? substr((string) $r->submitted_on, 0, 10) : null,
                'reply_file_id' => $r->reply_file_id,
                'reply_version' => $r->replyVersion?->summary(),
                'files' => $case->links->where('round_id', $r->id)->sortBy('id')->map($file)->values(),
                'annexes' => $r->annexes->map(fn (Annex $a) => [
                    'id' => $a->id,
                    'parent_file_id' => $a->parent_file_id,
                    'letter' => Annex::letter($a->position),
                    'title' => $a->title,
                    'file' => $a->file->summary(),
                    'submitted_version' => $a->submittedVersion?->summary(),
                ])->values(),
            ])->values(),
        ];
    }

    public function store(Request $request): JsonResponse
    {
        $data = $request->validate(self::DETAILS);
        $case = DB::transaction(fn () => $this->cases->create($data, $request->user()->id));

        return response()->json($case->load('rounds', 'dueDates', 'owner')->summary(), 201);
    }

    /** The short code cannot change, because file names carry it. */
    public function update(Request $request, CaseRecord $case): array
    {
        $rules = collect(self::DETAILS)->except('short_code')->map(fn ($r) => ['sometimes', ...$r])->all();
        $data = $request->validate($rules + ['closed' => ['sometimes', 'boolean']]);
        if (array_key_exists('closed', $data)) {
            $data['closed_at'] = $data['closed'] ? ($case->closed_at ?? now()) : null;
            unset($data['closed']);
        }
        if (array_key_exists('owner_id', $data) && $data['owner_id'] === null) {
            unset($data['owner_id']);
        }
        DB::transaction(fn () => Audit::update($case, $data, 'case.updated', "Changed case {$case->short_code}"));

        return $case->load('rounds', 'dueDates', 'owner')->summary();
    }

    public function startRound(Request $request, CaseRecord $case): JsonResponse
    {
        $data = $request->validate(self::ROUND + ['notice_file_id' => ['required', 'integer', 'exists:files,id']]);
        $round = $this->cases->startRound($case, Document::findOrFail($data['notice_file_id']), $data, $request->user()->id);

        return response()->json($round->only(['id', 'round_no']), 201);
    }

    /** Adds files that are already in the vault. */
    public function addFiles(Request $request, CaseRecord $case): JsonResponse
    {
        $data = $request->validate([
            'file_ids' => ['required', 'array', 'max:50'],
            'file_ids.*' => ['integer', 'distinct', 'exists:files,id'],
            'round_id' => ['nullable', 'integer'],
            'label' => ['required', Rule::in(CaseFile::LABELS)],
        ]);
        DB::transaction(function () use ($case, $data, $request) {
            [$case, $round] = $this->cases->resolve(['case_id' => $case->id, 'round_id' => $data['round_id'] ?? null], $request->user()->id);
            foreach (Document::findMany($data['file_ids']) as $file) {
                $this->cases->attach($case, $round, $file, $data['label']);
            }
        }, 3);

        return response()->json(null, 204);
    }

    public function moveFile(Request $request, CaseFile $caseFile): JsonResponse
    {
        $data = $request->validate(['round_id' => ['present', 'nullable', 'integer'], 'label' => ['required', Rule::in(CaseFile::LABELS)]]);
        $this->cases->move($caseFile, $data['round_id'], $data['label']);

        return response()->json(null, 204);
    }

    public function removeFile(CaseFile $caseFile): JsonResponse
    {
        $this->cases->detach($caseFile);

        return response()->json(null, 204);
    }

    public function addAnnexes(Request $request, CaseRound $round): JsonResponse
    {
        $data = $request->validate([
            'parent_file_id' => ['required', 'integer'],
            'file_ids' => ['required', 'array', 'max:50'],
            'file_ids.*' => ['integer', 'distinct', 'exists:files,id'],
        ]);
        $files = Document::findMany($data['file_ids'])->sortBy(fn (Document $f) => array_search($f->id, $data['file_ids']));
        $this->cases->addAnnexes($round, $data['parent_file_id'], $files);

        return response()->json(null, 204);
    }

    public function orderAnnexes(Request $request, CaseRound $round): JsonResponse
    {
        $data = $request->validate(['parent_file_id' => ['required', 'integer'], 'order' => ['required', 'array'], 'order.*' => ['integer', 'distinct']]);
        $this->cases->orderAnnexes($round, $data['parent_file_id'], $data['order']);

        return response()->json(null, 204);
    }

    public function renameAnnex(Request $request, Annex $annex): JsonResponse
    {
        $this->cases->renameAnnex($annex, $request->validate(['title' => ['required', 'string', 'max:200']])['title']);

        return response()->json(null, 204);
    }

    public function removeAnnex(Annex $annex): JsonResponse
    {
        $this->cases->removeAnnex($annex);

        return response()->json(null, 204);
    }

    public function submit(Request $request, CaseRound $round): JsonResponse
    {
        $data = $request->validate([
            'submitted_on' => ['required', 'date_format:Y-m-d'],
            'reply_file_id' => ['required', 'integer'],
            'without_proof' => ['sometimes', 'boolean'],
        ]);
        $this->cases->submit($round, $data['submitted_on'], $data['reply_file_id'], $data['without_proof'] ?? false, $request->user()->id);

        return response()->json(null, 204);
    }

    /** The stored copies to put in a submission folder: what was sent, or the latest before sending (T13). */
    public function submission(Request $request, CaseRound $round): Collection
    {
        $replyId = $round->reply_file_id ?? (int) $request->validate(['reply_file_id' => ['required', 'integer']])['reply_file_id'];
        abort_unless(CaseFile::where('round_id', $round->id)->where('file_id', $replyId)->where('label', 'reply')->exists(), 404);
        $latest = fn (int $fileId) => Version::where('file_id', $fileId)->where('status', Version::STORED)->orderByDesc('version_no')->first();
        $row = fn (string $name, ?string $title, ?Version $version) => ['name' => $name, 'title' => $title, 'version' => $version?->summary()];

        return collect([$row('Reply', null, $round->replyVersion ?? $latest($replyId))])
            ->concat($round->annexes()->with('submittedVersion')->where('parent_file_id', $replyId)->get()
                ->map(fn (Annex $a) => $row('Annex-'.Annex::letter($a->position), $a->title, $a->submittedVersion ?? $latest($a->file_id))));
    }
}
