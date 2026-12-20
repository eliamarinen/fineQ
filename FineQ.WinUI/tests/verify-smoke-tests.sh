#!/bin/sh
# Static checks for the WinUI smoke-test project. This does not compile anything;
# building and running the tests needs Windows, the .NET 10 SDK and fineq_ffi.dll.
set -eu

root=$(CDPATH= cd -- "$(dirname -- "$0")/../.." && pwd)
here="$root/FineQ.WinUI/tests"
app_csproj="$root/FineQ.WinUI/FineQ.WinUI.csproj"
test_csproj="$here/FineQ.WinUI.SmokeTests.csproj"
source="$here/SmokeTests.cs"
props="$here/Directory.Build.props"

passes=0
failures=0

pass() {
    passes=$((passes + 1))
    printf 'PASS  %s\n' "$1"
}

fail() {
    failures=$((failures + 1))
    printf 'FAIL  %s\n' "$1"
}

check_file() {
    if [ -f "$1" ]; then
        pass "$2"
    else
        fail "$2 (missing: $3)"
    fi
}

check_file "$source" "SmokeTests.cs exists" "FineQ.WinUI/tests/SmokeTests.cs"
check_file "$test_csproj" "test project exists" "FineQ.WinUI/tests/FineQ.WinUI.SmokeTests.csproj"
check_file "$props" "test Directory.Build.props exists" "FineQ.WinUI/tests/Directory.Build.props"

if grep -Fq '#if FINEQ_WINUI_SMOKE_TEST' "$source" && grep -Fq '#endif' "$source"; then
    pass "SmokeTests.cs is guarded by FINEQ_WINUI_SMOKE_TEST"
else
    fail "SmokeTests.cs must be guarded by FINEQ_WINUI_SMOKE_TEST"
fi

if grep -Eq 'using (System\.Reflection|System\.Windows([.;]|$))' "$source" \
    || grep -Eq 'Assembly\.Load|GetMethod\(|GetProperty\(|Invoke\(' "$source"; then
    fail "SmokeTests.cs must use compile-time types, not WPF or reflection"
else
    pass "SmokeTests.cs is free of WPF and reflection probes"
fi

if grep -Fq 'using FineQ.Windows.Services;' "$source" \
    && grep -Fq 'using FineQ.Windows.ViewModels;' "$source" \
    && grep -Fq 'using FineQ.Windows.Controls;' "$source" \
    && grep -Fq 'using FineQ.Windows.Views;' "$source"; then
    pass "SmokeTests.cs binds directly to the WinUI app namespaces"
else
    fail "SmokeTests.cs is missing direct WinUI namespace references"
fi

if grep -Fq '<TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>' "$test_csproj" \
    && grep -Fq '<OutputType>Exe</OutputType>' "$test_csproj" \
    && grep -Fq '<AssemblyName>FineQ.WinUI.SmokeTests</AssemblyName>' "$test_csproj"; then
    pass "test project targets net10.0-windows10.0.26100.0 and owns its entry assembly"
else
    fail "test project target/assembly properties differ from the WinUI app contract"
fi

if grep -Fq '<DefineConstants>$(DefineConstants);FINEQ_WINUI_SMOKE_TEST</DefineConstants>' "$test_csproj"; then
    pass "test project defines FINEQ_WINUI_SMOKE_TEST"
else
    fail "test project does not define FINEQ_WINUI_SMOKE_TEST"
fi

if grep -Fq '<ProjectReference Include="../FineQ.WinUI.csproj" />' "$test_csproj"; then
    pass "test project references FineQ.WinUI.csproj"
else
    fail "test project does not reference FineQ.WinUI.csproj"
fi

if grep -Fq 'fineq_ffi.cs' "$test_csproj"; then
    fail "test project links the generated bindings into a second assembly"
else
    pass "test project uses the app's generated bindings without a second copy"
fi

if grep -Fq '<Compile Remove="tests/**/*.cs" />' "$app_csproj" \
    && grep -Fq '<InternalsVisibleTo Include="FineQ.WinUI.SmokeTests" />' "$app_csproj"; then
    pass "app project excludes test sources and grants internal access to the test assembly"
else
    fail "app project is missing tests/**/*.cs exclusion or InternalsVisibleTo"
fi

if grep -Fq 'target/windows-winui-smoke' "$props"; then
    pass "test build output is routed under target/windows-winui-smoke"
else
    fail "test build output is not routed outside FineQ.WinUI"
fi

printf '\n%d passed, %d failed\n' "$passes" "$failures"
if [ "$failures" -gt 0 ]; then
    printf 'RESULT: FAIL (static checks only; nothing was compiled)\n'
    exit 1
fi
printf 'RESULT: PASS (static checks only; nothing was compiled)\n'
