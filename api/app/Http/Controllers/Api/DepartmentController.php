<?php

namespace App\Http\Controllers\Api;

use App\Exceptions\BusinessRuleException;
use App\Http\Controllers\Controller;
use App\Models\Department;
use App\Support\Audit;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Collection;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\Rule;

class DepartmentController extends Controller
{
    /** Every department with its types. The app hides the ones switched off. */
    public function index(): Collection
    {
        return Department::with(['types' => fn ($q) => $q->orderBy('name')])->orderBy('name')->get()->map(fn (Department $d) => [
            ...$this->row($d),
            'types' => $d->types->map->only(['id', 'department_id', 'code', 'name', 'is_active']),
        ]);
    }

    public function store(Request $request): JsonResponse
    {
        $data = $this->validated($request);
        $department = DB::transaction(function () use ($data) {
            $department = Department::create($data);
            Audit::log('department.created', "Added department {$department->code}", $department);

            return $department;
        });

        return response()->json($this->row($department), 201);
    }

    public function update(Request $request, Department $department): array
    {
        $data = $this->validated($request, $department);
        DB::transaction(function () use ($department, $data) {
            Department::whereKey($department->id)->lockForUpdate()->first();
            if (($data['code'] ?? $department->code) !== $department->code && $department->files()->exists()) {
                throw new BusinessRuleException('This code is already used in folder names, so it cannot be changed.', ['code' => ['This code is already used in folder names.']]);
            }
            Audit::update($department, $data, 'department.updated', "Changed department {$department->code}");
        });

        return $this->row($department);
    }

    private function validated(Request $request, ?Department $department = null): array
    {
        if ($request->has('code')) {
            $request->merge(['code' => strtoupper(trim((string) $request->input('code')))]);
        }
        $needed = $department ? 'sometimes' : 'required';

        return $request->validate([
            'code' => [$needed, 'string', 'regex:/^[A-Z0-9]{2,10}$/', Rule::unique('departments')->ignore($department)],
            'name' => [$needed, 'string', 'max:100'],
            'is_active' => ['sometimes', 'boolean'],
        ], ['code.regex' => 'Use 2 to 10 letters or numbers, such as TAX.']);
    }

    private function row(Department $department): array
    {
        return $department->only(['id', 'code', 'name', 'is_active']);
    }
}
