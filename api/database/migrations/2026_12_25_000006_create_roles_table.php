<?php

use Illuminate\Database\Migrations\Migration;
use Illuminate\Database\Schema\Blueprint;
use Illuminate\Support\Facades\DB;
use Illuminate\Support\Facades\Schema;

return new class extends Migration
{
    public function up(): void
    {
        Schema::create('roles', function (Blueprint $table) {
            $table->id();
            $table->string('name', 60)->unique();
            $table->boolean('is_admin')->default(false); // holds every permission, also ones added later
            $table->json('permissions');
            $table->timestamps();
        });
        $now = ['created_at' => now(), 'updated_at' => now()];
        $admin = DB::table('roles')->insertGetId(['name' => 'Admin', 'is_admin' => true, 'permissions' => '[]'] + $now);
        $staff = DB::table('roles')->insertGetId(['name' => 'Staff', 'is_admin' => false,
            'permissions' => json_encode(['files.create', 'files.restore', 'files.final', 'cases.manage', 'cases.submit'])] + $now);

        Schema::table('users', fn (Blueprint $table) => $table->foreignId('role_id')->nullable()->constrained()->restrictOnDelete());
        DB::table('users')->where('role', 'admin')->update(['role_id' => $admin]);
        DB::table('users')->where('role', 'staff')->update(['role_id' => $staff]);
        Schema::table('users', fn (Blueprint $table) => $table->dropColumn('role'));
        Schema::table('users', fn (Blueprint $table) => $table->unsignedBigInteger('role_id')->nullable(false)->change());
    }

    public function down(): void
    {
        Schema::table('users', fn (Blueprint $table) => $table->enum('role', ['staff', 'admin'])->default('staff'));
        DB::table('users')->whereIn('role_id', DB::table('roles')->where('is_admin', true)->pluck('id'))->update(['role' => 'admin']);
        Schema::table('users', fn (Blueprint $table) => $table->dropConstrainedForeignId('role_id'));
        Schema::dropIfExists('roles');
    }
};
