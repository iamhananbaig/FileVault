<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\CaseOrder;
use App\Models\CaseRecord;
use App\Models\Hearing;
use App\Services\HearingService;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Validation\Rule;

class HearingController extends Controller
{
    private const DETAILS = [
        'place' => ['nullable', 'string', 'max:200'],
        'officer' => ['nullable', 'string', 'max:200'],
        'attendees' => ['nullable', 'string', 'max:300'],
    ];

    public function __construct(private readonly HearingService $hearings) {}

    public function store(Request $request, CaseRecord $case): JsonResponse
    {
        $data = $request->validate(self::DETAILS + ['starts_at' => ['required', 'date_format:Y-m-d H:i'], 'round_id' => ['nullable', 'integer']]);

        return response()->json(['id' => $this->hearings->fix($case, $data)->id], 201);
    }

    public function update(Request $request, Hearing $hearing): JsonResponse
    {
        $this->hearings->correct($hearing, $request->validate(self::DETAILS + ['starts_at' => ['sometimes', 'date_format:Y-m-d H:i']]));

        return response()->json(null, 204);
    }

    public function destroy(Hearing $hearing): JsonResponse
    {
        $this->hearings->remove($hearing);

        return response()->json(null, 204);
    }

    public function result(Request $request, Hearing $hearing): JsonResponse
    {
        $this->hearings->recordResult($hearing, $request->validate([
            'result' => ['required', Rule::in(Hearing::RESULTS)],
            'notes' => ['nullable', 'string', 'max:1000'],
            'next_starts_at' => ['nullable', 'required_if:result,adjourned', 'date_format:Y-m-d H:i'],
            'documents_due_on' => ['nullable', 'required_if:result,documents', 'date_format:Y-m-d'],
        ]));

        return response()->json(null, 204);
    }

    public function submit(Request $request, Hearing $hearing): JsonResponse
    {
        $this->hearings->submitPapers($hearing, $request->validate(['submitted_on' => ['required', 'date_format:Y-m-d']])['submitted_on']);

        return response()->json(null, 204);
    }

    public function storeOrder(Request $request, CaseRecord $case): JsonResponse
    {
        $order = $this->hearings->recordOrder($case, $request->validate([
            ...self::orderRules(),
            'file_id' => ['nullable', 'integer', 'exists:files,id'],
            'round_due_on' => ['nullable', 'date_format:Y-m-d'],
        ]));

        return response()->json(['id' => $order->id], 201);
    }

    public function updateOrder(Request $request, CaseOrder $order): JsonResponse
    {
        $this->hearings->correctOrder($order, $request->validate(self::orderRules()));

        return response()->json(null, 204);
    }

    public function destroyOrder(CaseOrder $order): JsonResponse
    {
        $this->hearings->removeOrder($order);

        return response()->json(null, 204);
    }

    /** @return array<string, list<mixed>> */
    private static function orderRules(): array
    {
        return [
            'order_no' => ['required', 'string', 'max:100'],
            'order_date' => ['required', 'date_format:Y-m-d'],
            'received_on' => ['required', 'date_format:Y-m-d', 'after_or_equal:order_date'],
            'result' => ['required', Rule::in(CaseOrder::RESULTS)],
            'amount' => ['nullable', 'numeric', 'min:0', 'max:9999999999999'],
        ];
    }

    /** Asks for the last date to pay or appeal, exactly as the order or an adviser gives it (H6). */
    public function nextStep(Request $request, CaseOrder $order): JsonResponse
    {
        $data = $request->validate([
            'next_step' => ['required', Rule::in(CaseOrder::STEPS)],
            'due_on' => ['nullable', 'required_unless:next_step,close', 'date_format:Y-m-d'],
        ]);
        $this->hearings->chooseStep($order, $data['next_step'], $data['due_on'] ?? null);

        return response()->json(null, 204);
    }

    public function appeal(Request $request, CaseOrder $order): JsonResponse
    {
        $data = $request->validate([
            'title' => ['required', 'string', 'max:200'],
            'short_code' => ['required', 'string', 'max:30'],
            'forum' => ['required', 'string', 'max:100'],
            'reference_no' => ['nullable', 'string', 'max:100'],
            'due_on' => ['required', 'date_format:Y-m-d'],
            'file_ids' => ['sometimes', 'array', 'max:50'],
            'file_ids.*' => ['integer', 'distinct', 'exists:files,id'],
        ]);

        return response()->json(['id' => $this->hearings->appeal($order, $data, $request->user()->id)->id], 201);
    }
}
