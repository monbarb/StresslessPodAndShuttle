# LaunchScheduler のテスト版をビルド（本体のソース + Tests\LSAutoTest.cs）。出力先の既定は %TEMP%\ls_autotest\ls_autotest.dll
cd "$(dirname "$0")/.."
SP="$(cygpath -w "$TEMP")\ls_autotest"; mkdir -p "$(cygpath -u "$SP")"
OUT="${1:-$SP\ls_autotest.dll}"
R="C:/Program Files (x86)/Steam/steamapps/common/RimWorld"
H="C:/Program Files (x86)/Steam/steamapps/workshop/content/294100/2009463077/1.7/Assemblies/0Harmony.dll"
args=(); for d in System.Runtime netstandard System.Private.CoreLib System.Collections System.Collections.NonGeneric System.Linq System.Core mscorlib System.Reflection System.Reflection.Primitives System.Diagnostics.Process System.Runtime.Extensions UnityStubs Waylith Waylith.UnityCompat Assembly-CSharp; do [ -f "$R/$d.dll" ] && args+=("-r:$R/$d.dll"); done
/c/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe -nologo -target:library -optimize -nostdlib -noconfig -out:"$OUT" "${args[@]}" -r:"$H" 'Source\*.cs' 'Tests\LSAutoTest.cs' 2>&1 | grep -E "error CS" | head -20
