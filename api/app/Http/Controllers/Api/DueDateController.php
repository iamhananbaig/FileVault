<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\Alert;
use App\Models\CaseFile;
use App\Models\CaseRecord;
use App\Models\DueDate;
use App\Models\User;
use App\Support\Audit;
use Carbon\CarbonImmutable;
use Illuminate\Database\Eloquent\Builder;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\Rule;

class DueDateController extends Controller
{
    /** Everything not done yet, soonest first. */
    public function index(): Collection
    {
        return $this->running()->orderBy('due_on')->limit(100)->get()->map->summary();
    }

    /** Every date in a period, also the ones already done. Dates of a closed case count only when they are done. */
    public function calendar(Request $request): Collection
    {
        $data = $request->validate([
            'from' => ['required', 'date_format:Y-m-d'],
            'to' => ['required', 'date_format:Y-m-d', 'after_or_equal:from', 'before:'.CarbonImmutable::parse($request->string('from')->toString() ?: 'today')->addDays(100)->toDateString()],
            'assigned_to' => ['nullable', 'integer'],
        ]);

        return DueDate::with('case', 'file', 'person', 'hearing')
            ->whereDate('due_on', '>=', $data['from'])->whereDate('due_on', '<=', $data['to'])
            ->where(fn ($q) => $q->whereNotNull('done_at')->orWhereDoesntHave('case', fn ($q) => $q->whereNotNull('closed_at')))
            ->when($data['assigned_to'] ?? null, fn ($q, $id) => $q->where('assigned_to', $id))
            ->orderBy('due_on')->orderBy('id')->get()
            ->map(fn (DueDate $d) => $d->summary() + ['starts_at' => $d->kind === 'hearing' ? $d->hearing?->starts_at->format('Y-m-d\TH:i:s') : null]);
    }

    /** Not done yet. A closed case gives no reminders, and reopening it brings them back. */
    private function running(): Builder
    {
        return DueDate::with('case', 'file', 'person')->whereNull('done_at')->whereDoesntHave('case', fn ($q) => $q->whereNotNull('closed_at'));
    }

    public function store(Request $request): JsonResponse
    {
        $data = $request->validate([
            'case_id' => ['required_without:file_id', 'prohibits:file_id', 'integer', 'exists:cases,id'],
            'file_id' => ['required_without:case_id', 'integer', 'exists:files,id'],
            'kind' => ['sometimes', Rule::in(['other', 'stay'])],
            'title' => ['required', 'string', 'max:200'],
            'due_on' => ['required', 'date_format:Y-m-d'],
            'assigned_to' => ['required', 'integer', 'exists:users,id,is_active,1'],
        ]);
        abort_if(isset($data['case_id']) && CaseRecord::find($data['case_id'])->closed_at, 422, 'This case is closed, so its dates give no reminders. Reopen it first.');
        $due = DB::transaction(function () use ($data) {
            $due = DueDate::create($data + ['original_due_on' => $data['due_on']]);
            Audit::log('due-date.created', "Added due date {$data['due_on']}: {$due->title}", $due);

            return $due;
        });

        return response()->json($due->summary(), 201);
    }

    /** A new date needs a reason. The original date stays, and reminders follow the new one (C4, T9). */
    public function update(Request $request, DueDate $dueDate): array
    {
        $data = $request->validate([
            'due_on' => ['sometimes', 'date_format:Y-m-d'],
            'change_reason' => ['required_with:due_on', 'string', 'max:500'],
            'extension_file_id' => ['nullable', 'integer', 'exists:files,id'],
            'assigned_to' => ['sometimes', 'integer', 'exists:users,id,is_active,1'],
            'done' => ['sometimes', 'boolean'],
        ]);
        abort_if(in_array($dueDate->kind, DueDate::FOLLOWED, true) && (isset($data['due_on']) || isset($data['done'])), 422,
            $dueDate->kind === 'hearing' ? 'Record the result of the hearing instead.' : 'Choose the next step for the order instead.');
        if (array_key_exists('done', $data)) {
            $data['done_at'] = $data['done'] ? ($dueDate->done_at ?? now()) : null;
            unset($data['done']);
        }
        DB::transaction(function () use ($dueDate, $data) {
            Audit::update($dueDate, $data, 'due-date.updated', "Changed due date: {$dueDate->title}");
            // The extension letter belongs with the round it extends.
            if (($letter = $data['extension_file_id'] ?? null) && $dueDate->case_id) {
                CaseFile::firstOrCreate(['case_id' => $dueDate->case_id, 'file_id' => $letter], ['round_id' => $dueDate->round_id, 'label' => 'extension']);
            }
        });

        return $dueDate->load('case', 'file', 'person')->summary();
    }

    /** What to show this user now: reminders for their own dates, and alerts (C2, C5). */
    public function notices(Request $request): array
    {
        $user = $request->user();
        $today = CarbonImmutable::today();
        $reminders = $this->running()
            // Dates of someone who was switched off go to the admins, so that they never remind nobody.
            ->where(fn ($q) => $q->where('assigned_to', $user->id)
                ->when($user->isAdmin(), fn ($q) => $q->orWhereHas('person', fn ($q) => $q->where('is_active', false))))
            ->whereDate('due_on', '<=', $today->addDays(7))->orderBy('due_on')->get()
            ->map(fn (DueDate $d) => ['due_date' => $d->summary(), 'scheduled_for' => $d->reminderFor($today)])
            ->filter(fn (array $r) => $r['scheduled_for'] && ! DB::table('reminders')->where('due_date_id', $r['due_date']['id'])
                ->where('user_id', $user->id)->whereDate('scheduled_for', '>=', $r['scheduled_for'])->exists());

        return [
            'reminders' => $reminders->values(),
            'alerts' => Alert::where('user_id', $user->id)->whereNull('seen_at')->oldest('id')->limit(50)->get(['id', 'file_id', 'message']),
        ];
    }

    public function seen(Request $request): JsonResponse
    {
        $data = $request->validate([
            'reminders' => ['present', 'array'],
            'reminders.*.due_date_id' => ['required', 'integer', 'exists:due_dates,id'],
            'reminders.*.scheduled_for' => ['required', 'date_format:Y-m-d'],
            'alerts' => ['present', 'array'],
            'alerts.*' => ['integer'],
        ]);
        $user = $request->user();
        DB::table('reminders')->insertOrIgnore(array_map(fn (array $r) => $r + ['user_id' => $user->id, 'shown_at' => now()], $data['reminders']));
        Alert::where('user_id', $user->id)->whereIn('id', $data['alerts'])->update(['seen_at' => now()]);

        return response()->json(null, 204);
    }

    /** Names to choose from when giving someone a case or date. */
    public function people(): Collection
    {
        return User::where('is_active', true)->orderBy('name')->get(['id', 'name']);
    }
}
