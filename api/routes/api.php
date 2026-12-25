<?php

use App\Http\Controllers\Api\AuditController;
use App\Http\Controllers\Api\AuthController;
use App\Http\Controllers\Api\BackupController;
use App\Http\Controllers\Api\CaseController;
use App\Http\Controllers\Api\DepartmentController;
use App\Http\Controllers\Api\DeviceController;
use App\Http\Controllers\Api\DocumentTypeController;
use App\Http\Controllers\Api\DueDateController;
use App\Http\Controllers\Api\FileController;
use App\Http\Controllers\Api\HearingController;
use App\Http\Controllers\Api\RoleController;
use App\Http\Controllers\Api\SessionController;
use App\Http\Controllers\Api\SettingController;
use App\Http\Controllers\Api\UserController;
use Illuminate\Support\Facades\Route;

/* Everything is under /api/v1. */

Route::post('/auth/login', [AuthController::class, 'login'])->middleware('throttle:login');
Route::post('/auth/refresh', [AuthController::class, 'refresh'])->middleware('throttle:refresh');

Route::middleware('auth:api')->group(function () {
    Route::get('/auth/me', [AuthController::class, 'me']);
    Route::post('/auth/logout', [AuthController::class, 'logout']);
    Route::put('/auth/password', [AuthController::class, 'changePassword'])->middleware('throttle:10,1');

    Route::middleware('password.current')->group(function () {
        Route::get('/departments', [DepartmentController::class, 'index']);
        Route::get('/files', [FileController::class, 'index']);
        Route::post('/files', [FileController::class, 'store'])->middleware('permission:files.create');
        Route::get('/files/{file}/versions', [FileController::class, 'versions']);
        Route::post('/files/{file}/versions', [FileController::class, 'storeVersion']);
        Route::put('/files/{file}/final', [FileController::class, 'final'])->middleware('permission:files.final');

        Route::apiResource('cases', CaseController::class)->only(['index', 'show']);
        Route::get('/rounds/{round}/submission', [CaseController::class, 'submission']);
        Route::post('/rounds/{round}/submit', [CaseController::class, 'submit'])->middleware('permission:cases.submit');
        Route::post('/hearings/{hearing}/submit', [HearingController::class, 'submit'])->middleware('permission:cases.submit');
        Route::get('/due-dates/calendar', [DueDateController::class, 'calendar']);
        Route::apiResource('due-dates', DueDateController::class)->only(['index']);
        Route::middleware('permission:cases.manage')->group(function () {
            Route::apiResource('cases', CaseController::class)->only(['store', 'update']);
            Route::post('/cases/{case}/rounds', [CaseController::class, 'startRound']);
            Route::post('/cases/{case}/files', [CaseController::class, 'addFiles']);
            Route::patch('/case-files/{caseFile}', [CaseController::class, 'moveFile']);
            Route::delete('/case-files/{caseFile}', [CaseController::class, 'removeFile']);
            Route::post('/rounds/{round}/annexes', [CaseController::class, 'addAnnexes']);
            Route::put('/rounds/{round}/annexes', [CaseController::class, 'orderAnnexes']);
            Route::post('/cases/{case}/hearings', [HearingController::class, 'store']);
            Route::patch('/hearings/{hearing}', [HearingController::class, 'update']);
            Route::delete('/hearings/{hearing}', [HearingController::class, 'destroy']);
            Route::post('/hearings/{hearing}/result', [HearingController::class, 'result']);
            Route::post('/hearings/{hearing}/annexes', [CaseController::class, 'addHearingAnnexes']);
            Route::put('/hearings/{hearing}/annexes', [CaseController::class, 'orderHearingAnnexes']);
            Route::post('/cases/{case}/orders', [HearingController::class, 'storeOrder']);
            Route::patch('/orders/{order}', [HearingController::class, 'updateOrder']);
            Route::delete('/orders/{order}', [HearingController::class, 'destroyOrder']);
            Route::post('/orders/{order}/next-step', [HearingController::class, 'nextStep']);
            Route::post('/orders/{order}/appeal', [HearingController::class, 'appeal']);
            Route::patch('/annexes/{annex}', [CaseController::class, 'renameAnnex']);
            Route::delete('/annexes/{annex}', [CaseController::class, 'removeAnnex']);
            Route::apiResource('due-dates', DueDateController::class)->only(['store', 'update']);
        });
        Route::get('/notices', [DueDateController::class, 'notices']);
        Route::post('/notices/seen', [DueDateController::class, 'seen']);
        Route::get('/people', [DueDateController::class, 'people']);

        Route::put('/files/{file}/favourite', [FileController::class, 'favourite']);
        Route::post('/files/{file}/restore', [FileController::class, 'restore'])->middleware('permission:files.restore');
        Route::post('/files/{file}/drafts', [FileController::class, 'startDraft']);
        Route::post('/files/presence', [FileController::class, 'presence']);
        Route::patch('/drafts/{draft}', [FileController::class, 'updateDraft']);
        Route::patch('/versions/{version}', [FileController::class, 'updateVersion']);
        Route::post('/versions/{version}/confirm', [FileController::class, 'confirm']);
        Route::put('/sessions', [SessionController::class, 'update']);

        // The chosen PC makes the backup, whoever is signed in there. The file is encrypted, and every PC needs the plan.
        Route::get('/settings', [SettingController::class, 'index']);
        Route::post('/backups', [BackupController::class, 'store']);
        Route::post('/backups/restore', [BackupController::class, 'restore'])->middleware('throttle:10,1');
        Route::get('/backups/{backup}/file', [BackupController::class, 'file']);
        Route::post('/backups/{backup}/confirm', [BackupController::class, 'confirm']);

        Route::middleware('permission:departments.manage')->group(function () {
            Route::apiResource('departments', DepartmentController::class)->only(['store', 'update']);
            Route::apiResource('document-types', DocumentTypeController::class)->only(['store', 'update']);
        });

        Route::middleware('permission:users.manage')->group(function () {
            Route::apiResource('users', UserController::class)->only(['index', 'store', 'update']);
            Route::apiResource('roles', RoleController::class)->except('show');
        });

        Route::get('/audit', [AuditController::class, 'index'])->middleware('permission:audit.view');

        Route::middleware('permission:settings.manage')->group(function () {
            Route::apiResource('devices', DeviceController::class)->only(['index', 'update']);
            Route::patch('/settings', [SettingController::class, 'update']);
        });
    });
});
