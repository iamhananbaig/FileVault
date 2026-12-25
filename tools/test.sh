#!/bin/sh
# Builds, then runs every test in groups that do not depend on each other. Results are in artifacts/tests.
# Builds into artifacts/build, so it works while Fincubed Vault itself is running.
# The speed test runs last, because it needs Excel to be closed.
cd "$(dirname "$0")/.." || exit 1
T=artifacts/tests
mkdir -p $T
dotnet build --nologo -v q --artifacts-path artifacts/build > $T/build.txt 2>&1 || { echo "BUILD FAILED"; grep error $T/build.txt | sort -u | cut -c1-250; exit 1; }
grep warning $T/build.txt | sort -u | cut -c1-250
D=artifacts/build/bin/FileVault.Tests/debug/FileVault.Tests.dll
P=${PHP_EXE:-$(ls -d "$HOME"/.config/herd/bin/php8*/php.exe 2>/dev/null | tail -1)}
run() { dotnet vstest $D --TestCaseFilter:"$2" > $T/$1.txt 2>&1; }
(cd api && "$P" vendor/bin/phpunit --colors=never > ../$T/php.txt 2>&1) &
run fast "Needs!=Excel&Needs!=Api&FullyQualifiedName!~HistoryTests" &
run restore "FullyQualifiedName~RestoreHistoryTests" &
run drafts "FullyQualifiedName~DraftHistoryTests" &
run api "FullyQualifiedName~ApiTests" &
run outage "FullyQualifiedName~ApiOutageTests" &
run screens "FullyQualifiedName~ScreenTests" &
run xlsx "DisplayName~Takes_one&DisplayName~xlsx" &
run xlsm "DisplayName~Takes_one&DisplayName~xlsm" &
run xls "DisplayName~Takes_one&DisplayName~56" &
run crash "FullyQualifiedName~crash_still" &
wait
run speed "FullyQualifiedName~Speed_tests"
failed=0
grep -q '"result":"passed"' $T/php.txt || failed=1
echo "php: $(tail -c 1500 $T/php.txt)"
for f in fast restore drafts api outage screens xlsx xlsm xls crash speed; do
  echo "$f: $(grep -E 'Passed!|Failed!|No test' $T/$f.txt | cut -c1-90)"
  grep -q 'Passed!' $T/$f.txt || failed=1
  grep -E "\[FAIL\]|Error Message" -A6 $T/$f.txt | cut -c1-250 | head -40
done
[ $failed = 0 ] || echo "SOME TESTS FAILED"
exit $failed
