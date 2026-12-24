<?php

namespace App\Http\Controllers\Api;

use App\Http\Controllers\Controller;
use App\Models\DocumentType;
use App\Support\Audit;
use App\Support\VaultName;
use Illuminate\Http\JsonResponse;
use Illuminate\Http\Request;
use Illuminate\Support\Facades\DB;
use Illuminate\Validation\ValidationException;

class DocumentTypeController extends Controller
{
    /** The folder name is made from the first name and never changes. */
    public function store(Request $request): JsonResponse
    {
        $data = $request->validate([
            'department_id' => ['required', 'integer', 'exists:departments,id'],
            'name' => ['required', 'string', 'max:50'],
        ]);
        $data['code'] = VaultName::clean($data['name']);
        if ($data['code'] === '') {
            throw ValidationException::withMessages(['name' => 'Enter a name with letters or numbers.']);
        }
        if (DocumentType::where('department_id', $data['department_id'])->whereRaw('lower(code) = ?', [mb_strtolower($data['code'])])->exists()) {
            throw ValidationException::withMessages(['name' => 'This department already has that type. It may be switched off.']);
        }
        $type = DB::transaction(function () use ($data) {
            $type = DocumentType::create($data);
            Audit::log('type.created', "Added type {$type->name}", $type);

            return $type;
        });

        return response()->json($this->row($type), 201);
    }

    public function update(Request $request, DocumentType $documentType): array
    {
        $data = $request->validate([
            'name' => ['sometimes', 'required', 'string', 'max:50'],
            'is_active' => ['sometimes', 'boolean'],
        ]);
        DB::transaction(fn () => Audit::update($documentType, $data, 'type.updated', "Changed type {$documentType->name}"));

        return $this->row($documentType);
    }

    private function row(DocumentType $type): array
    {
        return $type->only(['id', 'department_id', 'code', 'name', 'is_active']);
    }
}
