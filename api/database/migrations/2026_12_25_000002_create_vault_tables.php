<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        Schema::create('departments', function (Blueprint $table) {
            $table->id();
            $table->string('code', 10)->unique();
            $table->string('name', 100);
            $table->boolean('is_active')->default(true);
            $table->timestamps();
        });

        Schema::create('document_types', function (Blueprint $table) {
            $table->id();
            $table->foreignId('department_id')->constrained()->restrictOnDelete();
            $table->string('code', 50); // the folder name
            $table->string('name', 100);
            $table->boolean('is_active')->default(true);
            $table->timestamps();
            $table->unique(['department_id', 'code']);
        });

        Schema::create('files', function (Blueprint $table) {
            $table->id();
            $table->uuid('request_key')->unique();
            $table->foreignId('document_type_id')->constrained()->restrictOnDelete();
            $table->string('subject', 200);
            $table->date('doc_date');
            $table->string('relative_path', 400)->unique();
            $table->enum('status', ['reserved', 'expired', 'active', 'final', 'missing'])->default('reserved');
            $table->unsignedInteger('current_version')->default(0);
            $table->foreignId('created_by')->constrained('users')->restrictOnDelete();
            $table->timestamps();
        });

        Schema::create('versions', function (Blueprint $table) {
            $table->id();
            $table->uuid('request_key')->unique();
            $table->foreignId('file_id')->constrained()->restrictOnDelete();
            $table->unsignedInteger('version_no');
            $table->char('sha256', 64)->nullable();
            $table->unsignedBigInteger('size')->nullable();
            $table->string('relative_path', 700);
            $table->enum('status', ['reserved', 'expired', 'stored'])->default('reserved');
            $table->text('changelog')->nullable();
            $table->foreignId('created_by')->constrained('users')->restrictOnDelete();
            $table->timestamp('stored_at')->nullable();
            $table->timestamps();
            $table->unique(['file_id', 'version_no']);
        });

        Schema::create('audit_log', function (Blueprint $table) {
            $table->id();
            $table->foreignId('user_id')->nullable()->constrained()->restrictOnDelete();
            $table->foreignId('device_id')->nullable()->constrained()->restrictOnDelete();
            $table->string('action', 50)->index();
            $table->string('subject_type', 50)->nullable();
            $table->unsignedBigInteger('subject_id')->nullable();
            $table->string('description');
            $table->json('details')->nullable();
            $table->string('ip', 45)->nullable();
            $table->timestamp('created_at')->nullable();
            $table->index(['subject_type', 'subject_id']);
        });

        Schema::create('settings', function (Blueprint $table) {
            $table->string('key', 50)->primary();
            $table->json('value')->nullable();
            $table->timestamps();
        });

        Schema::create('backups', function (Blueprint $table) {
            $table->id();
            $table->date('backup_date')->unique();
            $table->char('sha256', 64);
            $table->unsignedBigInteger('size');
            $table->enum('status', ['created', 'stored'])->default('created');
            $table->foreignId('stored_by')->nullable()->constrained('users')->restrictOnDelete();
            $table->timestamp('stored_at')->nullable();
            $table->timestamps();
        });
    }

    public function down(): void
    {
        foreach (['backups', 'settings', 'audit_log', 'versions', 'files', 'document_types', 'departments'] as $table) {
            Schema::dropIfExists($table);
        }
    }
};
