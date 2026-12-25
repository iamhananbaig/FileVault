<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        Schema::table('hearings', fn (Blueprint $table) => $table->timestamp('result_at')->nullable());
        DB::table('hearings')->whereNotNull('result')->update(['result_at' => DB::raw('updated_at')]);
        Schema::table('refresh_tokens', fn (Blueprint $table) => $table->boolean('is_retry')->default(false)); // given again, because the first answer was lost
    }

    public function down(): void
    {
        Schema::table('refresh_tokens', fn (Blueprint $table) => $table->dropColumn('is_retry'));
        Schema::table('hearings', fn (Blueprint $table) => $table->dropColumn('result_at'));
    }
};
