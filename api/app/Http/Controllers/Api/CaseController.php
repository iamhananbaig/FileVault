<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\Annex;
use App\Models\CaseFile;
use App\Models\CaseOrder;
use App\Models\CaseRecord;
use App\Models\CaseRound;
use App\Models\Document;
use App\Models\Hearing;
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
        'owner_id' => ['nullable', 'integer', 'exists:users,id,is_active,1'],
    ];

    public const ROUND = [
        'notice_no' => ['nullable', 'string', 'max:100'],
        'received_on' => ['required', 'date_format:Y-m-d'],
        'due_on' => ['required', 'date_format:Y-m-d'],
        'assigned_to' => ['nullable', 'integer', 'exists:users,id,is_active,1'],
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
                        foreach (['title', 'short_code', 'authority', 'tax_type', 'tax_period', 'reference_no', 'forum'] as $column) {
                            $q->orWhereRaw("{$column} like ? escape '!'", [$like]);
                        }
                        $q->orWhereHas('rounds', fn ($q) => $q->whereRaw("notice_no like ? escape '!'", [$like]));
                        $q->orWhereHas('orders', fn ($q) => $q->whereRaw("order_no like ? escape '!'", [$like]));
                    });
                }
            })
            ->latest('id')->limit(100)->get()->map->summary();
    }

    /** Everything the case screen shows, newest round first (T3). */
    public function show(CaseRecord $case): array
    {
        $case->load(['owner', 'rounds.annexes.file', 'rounds.annexes.submittedVersion.creator', 'rounds.replyVersion.creator', 'links.file', 'links.submittedVersion.creator', 'hearings.annexes.file', 'hearings.annexes.submittedVersion.creator', 'orders.appeal', 'dueDates.person', 'dueDates.case', 'dueDates.file']);
        $file = fn (CaseFile $l) => ['link_id' => $l->id, 'label' => $l->label, 'file' => $l->file->summary(), 'submitted_version' => $l->submittedVersion?->summary()];
        $annex = fn (Annex $a) => [
            'id' => $a->id,
            'parent_file_id' => $a->parent_file_id,
            'letter' => Annex::letter($a->position),
            'title' => $a->title,
            'file' => $a->file->summary(),
            'submitted_version' => $a->submittedVersion?->summary(),
        ];
        $day = fn ($date) => $date ? substr((string) $date, 0, 10) : null;

        return $case->summary() + [
            'files' => $case->links->whereNull('round_id')->whereNull('hearing_id')->map($file)->values(),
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
                'kind' => $r->kind,
                'annexes' => $r->annexes->map($annex)->values(),
            ])->values(),
            'hearings' => $case->hearings->map(fn (Hearing $h) => $h->only(['id', 'hearing_no', 'round_id', 'place', 'officer', 'attendees', 'result', 'notes']) + [
                'starts_at' => $h->starts_at->format('Y-m-d\TH:i:s'),
                'next_starts_at' => $case->hearings->firstWhere('id', $h->next_hearing_id)?->starts_at->format('Y-m-d\TH:i:s'),
                'submitted_on' => $day($h->submitted_on),
                'files' => $case->links->where('hearing_id', $h->id)->sortBy('id')->map($file)->values(),
                'annexes' => $h->annexes->map($annex)->values(),
            ])->values(),
            'orders' => $case->orders->map(fn (CaseOrder $o) => $o->only(['id', 'order_no', 'result', 'amount', 'next_step', 'file_id']) + [
                'order_date' => $day($o->order_date),
                'received_on' => $day($o->received_on),
                'appeal_case_id' => $o->appeal?->id,
                // An appeal order that sent the matter back has its next step in the original case.
                'needs_next_step' => $o->next_step === null && ! ($o->result === 'sent back' && $case->parent_case_id),
            ])->values(),
            'chain' => $case->chain(),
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
        $case = DB::transaction(function () use ($case, $data) {
            $case = $this->cases->lock($case->id);
            if (isset($data['owner_id'])) {
                $this->cases->giveTo($case, $data['owner_id']);
            }
            if (isset($data['closed'])) {
                $data['closed_at'] = $data['closed'] ? ($case->closed_at ?? now()) : null;
            }
            Audit::update($case, collect($data)->except('closed', 'owner_id')->all(), 'case.updated', "Changed case {$case->short_code}");
            $this->cases->tellOriginal($case);

            return $case;
        }, 3);

        return $case->load('rounds', 'dueDates', 'owner')->summary();
    }

    public function startRound(Request $request, CaseRecord $case): JsonResponse
    {
        $data = $request->validate(self::ROUND + ['notice_file_id' => ['required', 'integer', 'exists:files,id']]);
        $round = $this->cases->startRound($case, Document::findOrFail($data['notice_file_id']), $data);

        return response()->json($round->only(['id', 'round_no']), 201);
    }

    /** Adds files that are already in the vault. */
    public function addFiles(Request $request, CaseRecord $case): JsonResponse
    {
        $data = $request->validate([
            'file_ids' => ['required', 'array', 'max:50'],
            'file_ids.*' => ['integer', 'distinct', 'exists:files,id'],
            'round_id' => ['nullable', 'integer'],
            'hearing_id' => ['nullable', 'integer', 'prohibits:round_id'],
            'label' => ['required', Rule::in(CaseFile::LABELS)],
        ]);
        DB::transaction(function () use ($case, $data, $request) {
            [$case, $round] = $this->cases->resolve(['case_id' => $case->id, 'round_id' => $data['round_id'] ?? null, 'hearing_id' => $data['hearing_id'] ?? null, 'label' => $data['label']], $request->user()->id);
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

    public function addHearingAnnexes(Request $request, Hearing $hearing): JsonResponse
    {
        return $this->addAnnexesTo($hearing, $request);
    }

    public function orderHearingAnnexes(Request $request, Hearing $hearing): JsonResponse
    {
        return $this->orderAnnexesOf($hearing, $request);
    }

    public function addAnnexes(Request $request, CaseRound $round): JsonResponse
    {
        return $this->addAnnexesTo($round, $request);
    }

    public function orderAnnexes(Request $request, CaseRound $round): JsonResponse
    {
        return $this->orderAnnexesOf($round, $request);
    }

    private function addAnnexesTo(CaseRound|Hearing $round, Request $request): JsonResponse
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

    private function orderAnnexesOf(CaseRound|Hearing $round, Request $request): JsonResponse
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
        abort_unless(CaseFile::where('round_id', $round->id)->where('file_id', $replyId)->whereIn('label', CaseFile::REPLIES)->exists(), 404);
        $latest = fn (int $fileId) => Version::where('file_id', $fileId)->where('status', Version::STORED)->orderByDesc('version_no')->first();
        $row = fn (string $name, ?string $title, ?Version $version) => ['name' => $name, 'title' => $title, 'version' => $version?->summary()];

        return collect([$row($round->kind === 'appeal' ? 'Appeal' : 'Reply', null, $round->replyVersion ?? $latest($replyId))])
            ->concat($round->annexes()->with('submittedVersion')->where('parent_file_id', $replyId)->get()
                ->map(fn (Annex $a) => $row('Annex-'.Annex::letter($a->position), $a->title, $a->submittedVersion ?? $latest($a->file_id))));
    }
}
