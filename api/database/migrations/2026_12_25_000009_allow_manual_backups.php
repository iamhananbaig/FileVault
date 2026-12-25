<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        Schema::table('backups', function (Blueprint $table) {
            $table->dropUnique(['backup_date']); // Several can be made by hand on one day.
            $table->boolean('is_manual')->default(false);
            $table->string('file_name', 100)->nullable();
            $table->index('backup_date');
        });
        foreach (DB::table('backups')->get() as $backup) {
            DB::table('backups')->where('id', $backup->id)->update(['file_name' => substr((string) $backup->backup_date, 0, 10).'_vault-db.sql.gz.enc']);
        }
        Schema::table('backups', fn (Blueprint $table) => $table->unique('file_name'));
    }

    /** Only works while no day has more than one backup. */
    public function down(): void
    {
        Schema::table('backups', function (Blueprint $table) {
            $table->dropUnique(['file_name']);
            $table->dropIndex(['backup_date']);
            $table->dropColumn(['is_manual', 'file_name']);
            $table->unique('backup_date');
        });
    }
};
