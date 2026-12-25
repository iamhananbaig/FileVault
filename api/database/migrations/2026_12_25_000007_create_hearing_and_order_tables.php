<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        Schema::create('hearings', function (Blueprint $table) {
            $table->id();
            $table->foreignId('case_id')->constrained('cases')->restrictOnDelete();
            $table->foreignId('round_id')->nullable()->constrained('case_rounds')->restrictOnDelete();
            $table->unsignedInteger('hearing_no');
            $table->dateTime('starts_at');
            $table->string('place', 200)->nullable();
            $table->string('officer', 200)->nullable();
            $table->string('attendees', 300)->nullable();
            $table->string('result', 20)->nullable(); // adjourned, documents or awaited; null until recorded
            $table->string('notes', 1000)->nullable();
            $table->foreignId('next_hearing_id')->nullable()->constrained('hearings')->restrictOnDelete();
            $table->date('submitted_on')->nullable(); // set once: the papers and their annexes are then locked
            $table->timestamps();
            $table->unique(['case_id', 'hearing_no']);
        });

        Schema::create('orders', function (Blueprint $table) {
            $table->id();
            $table->foreignId('case_id')->constrained('cases')->restrictOnDelete();
            $table->string('order_no', 100);
            $table->date('order_date');
            $table->date('received_on');
            $table->string('result', 20); // for us, partly, against us or sent back
            $table->decimal('amount', 15, 2)->nullable();
            $table->string('next_step', 20)->nullable(); // pay, appeal or close; the app warns while it is null
            $table->foreignId('file_id')->nullable()->constrained()->restrictOnDelete();
            $table->timestamps();
        });

        Schema::table('cases', function (Blueprint $table) {
            $table->string('forum', 100)->nullable();
            $table->foreignId('parent_case_id')->nullable()->constrained('cases')->restrictOnDelete();
            $table->foreignId('appealed_order_id')->nullable()->unique()->constrained('orders')->restrictOnDelete();
            $table->string('last_event', 30)->default('Open'); // the status, unless the case is closed (T8)
        });
        foreach (DB::table('case_rounds')->orderBy('id')->get() as $round) {
            DB::table('cases')->where('id', $round->case_id)->update(['last_event' => $round->submitted_on ? 'Waiting for authority' : 'Reply due']);
        }

        Schema::table('case_rounds', function (Blueprint $table) {
            $table->string('kind', 20)->default('notice'); // notice, appeal or sent back
            $table->foreignId('from_order_id')->nullable()->constrained('orders')->restrictOnDelete();
        });
        Schema::table('case_file', function (Blueprint $table) {
            $table->string('label', 20)->change(); // was a fixed list; the API checks it
            $table->foreignId('hearing_id')->nullable()->constrained()->restrictOnDelete();
            $table->foreignId('submitted_version_id')->nullable()->constrained('versions')->restrictOnDelete();
        });
        Schema::table('annexes', function (Blueprint $table) {
            $table->unsignedBigInteger('round_id')->nullable()->change();
            $table->foreignId('hearing_id')->nullable()->constrained()->restrictOnDelete();
            $table->unique(['hearing_id', 'parent_file_id', 'file_id']);
        });
        Schema::table('due_dates', function (Blueprint $table) {
            $table->string('kind', 20)->default('other')->change();
            $table->foreignId('hearing_id')->nullable()->constrained()->restrictOnDelete();
            $table->foreignId('order_id')->nullable()->constrained()->restrictOnDelete();
        });
    }

    /** Only works while no hearing or appeal papers were filed, because the old tables cannot hold them. */
    public function down(): void
    {
        Schema::table('due_dates', function (Blueprint $table) {
            $table->dropConstrainedForeignId('order_id');
            $table->dropConstrainedForeignId('hearing_id');
        });
        Schema::table('annexes', function (Blueprint $table) {
            $table->dropForeign(['hearing_id']);
            $table->dropUnique(['hearing_id', 'parent_file_id', 'file_id']);
            $table->dropColumn('hearing_id');
        });
        Schema::table('case_file', function (Blueprint $table) {
            $table->dropConstrainedForeignId('submitted_version_id');
            $table->dropConstrainedForeignId('hearing_id');
        });
        Schema::table('case_rounds', function (Blueprint $table) {
            $table->dropConstrainedForeignId('from_order_id');
            $table->dropColumn('kind');
        });
        Schema::table('cases', function (Blueprint $table) {
            $table->dropForeign(['appealed_order_id']);
            $table->dropUnique(['appealed_order_id']);
            $table->dropConstrainedForeignId('parent_case_id');
            $table->dropColumn(['appealed_order_id', 'forum', 'last_event']);
        });
        Schema::dropIfExists('orders');
        Schema::dropIfExists('hearings');
    }
};
