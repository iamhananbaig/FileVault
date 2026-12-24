<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        Schema::create('cases', function (Blueprint $table) {
            $table->id();
            $table->string('title', 200);
            $table->string('short_code', 40)->unique(); // carried in file names
            $table->string('authority', 100)->nullable();
            $table->string('tax_type', 100)->nullable();
            $table->string('tax_period', 100)->nullable();
            $table->string('reference_no', 100)->nullable();
            $table->foreignId('owner_id')->constrained('users')->restrictOnDelete();
            $table->foreignId('created_by')->constrained('users')->restrictOnDelete();
            $table->timestamp('closed_at')->nullable();
            $table->timestamps();
        });

        Schema::create('case_rounds', function (Blueprint $table) {
            $table->id();
            $table->foreignId('case_id')->constrained('cases')->restrictOnDelete();
            $table->unsignedInteger('round_no');
            $table->string('notice_no', 100)->nullable();
            $table->date('received_on');
            $table->date('submitted_on')->nullable(); // set once: the round is then locked
            $table->foreignId('reply_file_id')->nullable()->constrained('files')->restrictOnDelete();
            $table->foreignId('reply_version_id')->nullable()->constrained('versions')->restrictOnDelete();
            $table->timestamps();
            $table->unique(['case_id', 'round_no']);
        });

        Schema::create('case_file', function (Blueprint $table) {
            $table->id();
            $table->foreignId('case_id')->constrained('cases')->restrictOnDelete();
            $table->foreignId('round_id')->nullable()->constrained('case_rounds')->restrictOnDelete();
            $table->foreignId('file_id')->constrained()->restrictOnDelete();
            $table->enum('label', ['notice', 'working', 'reply', 'proof', 'extension', 'hearing paper', 'order', 'stay', 'other']);
            $table->timestamps();
            $table->unique(['case_id', 'file_id']);
        });

        Schema::create('annexes', function (Blueprint $table) {
            $table->id();
            $table->foreignId('round_id')->constrained('case_rounds')->restrictOnDelete();
            $table->foreignId('parent_file_id')->constrained('files')->restrictOnDelete();
            $table->foreignId('file_id')->constrained()->restrictOnDelete();
            $table->unsignedInteger('position');
            $table->string('title', 200);
            $table->foreignId('submitted_version_id')->nullable()->constrained('versions')->restrictOnDelete();
            $table->timestamps();
            $table->unique(['round_id', 'parent_file_id', 'file_id']);
        });

        Schema::create('due_dates', function (Blueprint $table) {
            $table->id();
            $table->foreignId('case_id')->nullable()->constrained('cases')->restrictOnDelete();
            $table->foreignId('round_id')->nullable()->constrained('case_rounds')->restrictOnDelete();
            $table->foreignId('file_id')->nullable()->constrained()->restrictOnDelete();
            $table->enum('kind', ['reply', 'other'])->default('other');
            $table->string('title', 200);
            $table->date('original_due_on');
            $table->date('due_on');
            $table->string('change_reason', 500)->nullable();
            $table->foreignId('extension_file_id')->nullable()->constrained('files')->restrictOnDelete();
            $table->foreignId('assigned_to')->constrained('users')->restrictOnDelete();
            $table->timestamp('done_at')->nullable();
            $table->timestamps();
            $table->index(['assigned_to', 'done_at', 'due_on']);
        });

        // One row for each reminder a user has seen. What is due is worked out from the date itself.
        Schema::create('reminders', function (Blueprint $table) {
            $table->id();
            $table->foreignId('due_date_id')->constrained()->cascadeOnDelete();
            $table->foreignId('user_id')->constrained()->cascadeOnDelete();
            $table->date('scheduled_for');
            $table->timestamp('shown_at');
            $table->unique(['due_date_id', 'user_id', 'scheduled_for']);
        });

        Schema::table('files', function (Blueprint $table) {
            $table->unsignedInteger('final_version')->nullable();
            $table->foreignId('final_by')->nullable()->constrained('users')->restrictOnDelete();
            $table->timestamp('final_at')->nullable();
        });

        Schema::table('versions', function (Blueprint $table) {
            $table->boolean('edited_here')->default(true); // false: found changed, so who did it is not known
        });

        Schema::create('alerts', function (Blueprint $table) {
            $table->id();
            $table->foreignId('user_id')->constrained()->cascadeOnDelete();
            $table->foreignId('file_id')->constrained()->restrictOnDelete();
            $table->string('message', 500);
            $table->timestamp('created_at')->nullable();
            $table->timestamp('seen_at')->nullable();
            $table->index(['user_id', 'seen_at']);
        });
    }

    public function down(): void
    {
        Schema::dropIfExists('alerts');
        Schema::table('versions', fn (Blueprint $table) => $table->dropColumn('edited_here'));
        Schema::table('files', function (Blueprint $table) {
            $table->dropConstrainedForeignId('final_by');
            $table->dropColumn(['final_version', 'final_at']);
        });
        foreach (['reminders', 'due_dates', 'annexes', 'case_file', 'case_rounds', 'cases'] as $table) {
            Schema::dropIfExists($table);
        }
    }
};
