<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        // An older version being edited. The main file stays as it is until the draft is finished.
        Schema::create('drafts', function (Blueprint $table) {
            $table->id();
            $table->uuid('request_key')->unique();
            $table->foreignId('file_id')->constrained()->restrictOnDelete();
            $table->unsignedInteger('based_on');
            $table->unsignedInteger('latest_version'); // the file's latest version when the draft was started
            $table->string('relative_path', 700);
            $table->foreignId('user_id')->constrained()->restrictOnDelete();
            $table->foreignId('device_id')->constrained()->restrictOnDelete();
            $table->enum('status', ['open', 'finished', 'discarded'])->default('open');
            $table->timestamps();
            $table->index(['file_id', 'status']);
        });

        Schema::table('versions', function (Blueprint $table) {
            // What the PC said it would store, so two PCs do not store the same content twice.
            $table->char('expected_sha256', 64)->nullable();
            $table->unsignedBigInteger('device_id')->nullable();
            $table->unsignedInteger('restored_from')->nullable();
            $table->unsignedInteger('based_on')->nullable();
            $table->foreignId('draft_id')->nullable()->constrained()->restrictOnDelete();
            $table->foreignId('changelog_by')->nullable()->constrained('users')->restrictOnDelete();
            $table->timestamp('changelog_at')->nullable();
        });

        Schema::create('open_sessions', function (Blueprint $table) {
            $table->id();
            $table->foreignId('file_id')->constrained()->restrictOnDelete();
            $table->foreignId('user_id')->constrained()->restrictOnDelete();
            $table->foreignId('device_id')->constrained()->restrictOnDelete();
            $table->timestamp('opened_at')->nullable();
            $table->timestamp('last_seen_at')->nullable();
            $table->timestamp('closed_at')->nullable();
            $table->index(['file_id', 'closed_at']);
        });
    }

    public function down(): void
    {
        Schema::dropIfExists('open_sessions');
        Schema::table('versions', function (Blueprint $table) {
            $table->dropConstrainedForeignId('changelog_by');
            $table->dropConstrainedForeignId('draft_id');
            $table->dropColumn(['expected_sha256', 'device_id', 'restored_from', 'based_on', 'changelog_at']);
        });
        Schema::dropIfExists('drafts');
    }
};
