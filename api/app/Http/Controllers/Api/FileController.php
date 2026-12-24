<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\Document;
use App\Models\Version;
use App\Services\FilingService;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Validation\Rule;

class FileController extends Controller
{
    public function __construct(private readonly FilingService $filing) {}

    /** Newest first. `path` finds one file by its place in the vault. */
    public function index(Request $request)
    {
        $data = $request->validate(['path' => ['nullable', 'string', 'max:400'], 'search' => ['nullable', 'string', 'max:100']]);

        return Document::query()
            ->whereNotIn('status', [Document::RESERVED, Document::EXPIRED])
            ->when($data['path'] ?? null, fn ($q, $path) => $q->whereRaw('lower(relative_path) = ?', [mb_strtolower($path)]))
            ->when($data['search'] ?? null, fn ($q, $text) => $q->where('relative_path', 'like', '%'.addcslashes($text, '%_\\').'%'))
            ->latest('id')->paginate(50)->through(fn (Document $f) => $f->summary());
    }

    /** Reserves the name, the folder and version 1. */
    public function store(Request $request): JsonResponse
    {
        $request->merge(['extension' => strtolower(ltrim((string) $request->input('extension'), '.'))]);
        $data = $request->validate([
            'request_key' => ['required', 'uuid'],
            'document_type_id' => ['required', 'integer', 'exists:document_types,id'],
            'doc_date' => ['required', 'date_format:Y-m-d'],
            'subject' => ['required', 'string', 'max:200'],
            'extension' => ['required', Rule::in(config('vault.extensions'))],
        ]);
        $file = $this->filing->reserveFile($data, $request->user()->id);

        return response()->json([
            'file' => $file->summary(),
            'version' => $file->versions()->where('version_no', 1)->firstOrFail()->summary(),
        ], $file->wasRecentlyCreated ? 201 : 200);
    }

    public function versions(Document $file): Collection
    {
        return $file->versions()->where('status', Version::STORED)->orderByDesc('version_no')->get()->map->summary();
    }

    /** Reserves the next version number. */
    public function storeVersion(Request $request, Document $file): JsonResponse
    {
        $data = $request->validate(['request_key' => ['required', 'uuid']]);
        $version = $this->filing->reserveVersion($file, $data['request_key'], $request->user()->id);

        return response()->json($version->summary(), $version->wasRecentlyCreated ? 201 : 200);
    }

    public function confirm(Request $request, Version $version): array
    {
        $data = $request->validate([
            'sha256' => ['required', 'string', 'regex:/^[0-9a-fA-F]{64}$/'],
            'size' => ['required', 'integer', 'min:0'],
        ]);

        return $this->filing->confirm($version, strtolower($data['sha256']), (int) $data['size'])->summary();
    }
}
