# MuseVB 컴파일러 + 폼 디자이너 + 통합 IDE (로드맵 5단계 구현, Windows 검증 진행 중, v0.2.0; 2026-12-13 Windows 첫 테스트 수정 + Git 연동 v1 + .NET 도구상자/Object Inspector 현대화 + 외부 DLL/OCX 참조·커스텀 컨트롤 + 프로그램/폼 아이콘 + Dock/Anchors + 상태 표시줄 인코딩/줄바꿈 + 등록된 COM/OCX 목록 + 문서 영역 상태 표시줄/참조 대화상자 안정화 + 실제 ActiveX(OCX) 호스팅)

VB6 소스를 C#으로 생성하고 Roslyn으로 컴파일해, 프레임워크 종속
작은 exe/dll을 만드는 커맨드 라인 컴파일러다. 전체 계획은
`MuseVB-ROADMAP.md`, 설계 배경은 `MuseVB-COMPILER-DESIGN.md` 참조.
배포 옵션과 크기표는 `DEPLOYMENT.md`, Windows 검증 항목은
`WINDOWS-CHECKLIST.md` 참조. 버전은 v0.2.0이다 (인터프리터
방식이 v0.1).

> **현재 상태**: 로드맵 5단계는 구현됐고 헤드리스 테스트로 검증되지만,
> OCX 디자인 타임 상태 저장(기존 OCX 프로젝트를 저장된 모습 그대로
> 열기, 내부 편집, 저장 후 다시 열기)과 설치 마법사의
> 설치·등록·제거 흐름은 Windows 검증이 아직 진행 중이다. 아래
> 설명 중 OCX 관련 항목은 구현된 동작과 검증 중인 동작이 섞여
> 있으니, "알려진 제한"을 함께 봐야 한다.

## 구조

```
src/MuseVB.Runtime/        런타임 라이브러리 (내장 함수, Err, 파일 입출력,
                        DotNet 폴백/JSON/HTTP, 헤드리스 컨트롤 스텁)
src/MuseVB.WinForms/       WinForms 래퍼 라이브러리 (VB6 컨트롤 이름/속성:
                        Caption/Value/ListIndex/AddItem, twips 좌표,
                        OLE 색상, MsgBox/InputBox 실제 대화상자)
src/MuseVB.Compiler.Core/  파서(기존 ANTLR 재사용) → AST → 의미 분석/코드 생성 → Roslyn
                        + FrmModel.cs (.frm 디자이너 모델/파서/직렬화,
                          폼 디자이너 3단계 B와 공유)
                        + WinFormsCodeGen.cs (.frm → WinForms 폼 생성)
                        + ActiveX/ (타입 라이브러리 모델, Windows
                          ITypeLib 리더, Ax<이름> 래퍼 생성, .frx
                          속성 가방, PE 비트수/실행 파일 RID 결정)
                        + Deployment.cs (배포 형태 5종, publish 배관)
                        + VersionInfo.cs / PeVersionResource.cs
                          (버전 정보 + exe VERSIONINFO/아이콘 스탬프)
                        + IcoFile.cs + DefaultIcon.cs (아이콘
                          파싱/검증, MuseVB 기본 아이콘 — 바이너리
                          .ico 없이 base64로 소스에 내장;
                          src/DefaultIcon.targets가 빌드 시
                          IDE/디자이너 ApplicationIcon용 .ico를
                          중간 폴더에 생성)
src/musevbc/               커맨드 라인 도구 (.bas/.cls/.frm/.vbp)
src/MuseVB.TypeLibHelper/  OCX 타입 라이브러리 리더 자식 프로세스
                        (OCX 비트수로 실행, 모델 JSON 반환)
src/MuseVB.Designer.Core/  디자이너 코어 (헤드리스, WinForms 의존 없음:
                        세션/선택/팔레트/스냅/속성 편집/핸들러 스텁/
                        musevbc 컴파일 명령 구성, Linux에서 테스트 가능)
src/MuseVB.Designer.UI/   디자이너 UI 공유 라이브러리 (테마, 캔버스,
                        컴포넌트 팔레트, Object Inspector — 디자이너
                        단독 셸과 통합 IDE가 함께 쓴다)
src/MuseVB.Designer/       폼 디자이너 단독 WinForms 셸 (Windows 전용)
src/MuseVB.IDE.Core/       IDE 코어 (헤드리스, WinForms 의존 없음:
                        .vbp 프로젝트 모델/세션, 새 프로젝트 템플릿,
                        VB6 토크나이저, 프로시저 스캐너, 찾기/바꾸기,
                        빌드 명령 구성·오류 목록 파싱, 최근 프로젝트)
src/MuseVB.Launcher/       프로젝트 비트수에 맞는 IDE 선택 런처
src/MuseVB.OcxSaveHelper/  격리된 OCX 상태 캡처 도우미 (같은 비트수)
src/MuseVB.IDE/            통합 IDE WinForms 셸 (프로젝트 탐색기,
                        디자인/코드 탭, 구문 강조 코드 편집기,
                        Build/Make/Run, 오류 목록, Windows 전용)
tests/MuseVB.Conformance/  적합성 하네스 (VB6 조각 컴파일·실행·대조)
tests/MuseVB.Samples/      샘플 10개 프로젝트 컴파일·동작 하네스 (헤드리스)
tests/MuseVB.WinFormsCheck/ .frm 왕복 + 샘플 WinForms 컴파일 검사
tests/MuseVB.DesignerCheck/ 디자이너 코어 검사 (샘플 .frm 왕복, 편집 연산,
                        핸들러 스텁, 편집본 WinForms 재컴파일)
tests/MuseVB.IdeCheck/     IDE 코어 검사 (.vbp 왕복, 프로젝트 연산,
                        템플릿 컴파일, 토크나이저/스캐너, 빌드 파싱)
samples/Hello.bas       샘플
DEPLOYMENT.md           배포 옵션 크기표와 기본값 결정 지점
WINDOWS-CHECKLIST.md    Windows 검증 체크리스트 (통합본)
package-release.sh/.ps1 릴리스 zip 만들기 (IDE+musevbc+샘플+문서)
Directory.Build.props   버전 0.2.0, Release PDB 제거
```

기존 인터프리터 코드는 건드리지 않는다. ANTLR 파서 생성 파일은
`src/MuseVB.Compiler.Core/Grammar/`에 복사해 두어 새 클론에서도
바로 빌드되고, 인터프리터 테스트 522개가 행동 명세다.
샘플 10개는 저장소 루트 `../examples/`에 있다.

## 사용법

```bash
export PATH="$HOME/.dotnet:$PATH"
dotnet build MuseVB.slnx -c Release
# 폼 프로젝트 → win-x64 WinForms exe (프레임워크 종속)
dotnet src/musevbc/bin/Release/net10.0/musevbc.dll ../examples/01-Calculator/Calculator.vbp /tmp/musevbout
# /tmp/musevbout: Calculator.exe(198,144, 기본 아이콘 포함) + Calculator.dll + runtimeconfig/deps.json
#              + MuseVB.Runtime.dll + MuseVB.WinForms.dll (실행 파일만)
# 생성된 Calculator.cs 등 중간 산출물은 프로젝트 옆 obj/ 폴더에 들어간다
# Windows + .NET 10 Desktop Runtime에서 Calculator.exe 실행
# 헤드리스 dll 모드 (스텁 컨트롤, 어디서든 실행):
dotnet src/musevbc/bin/Release/net10.0/musevbc.dll ../examples/01-Calculator/Calculator.vbp /tmp/musevbout --headless
# 콘솔/라이브러리:
dotnet src/musevbc/bin/Release/net10.0/musevbc.dll samples/Hello.bas /tmp/musevbout
dotnet /tmp/musevbout/Hello.dll
# 폼 디자이너 (Windows + .NET 10 Desktop Runtime에서 실행):
dotnet publish src/MuseVB.Designer -c Release -r win-x64 --self-contained false -o publish/designer
publish\designer\MuseVB.Designer.exe ..\examples\01-Calculator\Form1.frm
# 디자이너의 Compile/Run(F5)은 같은 폴더의 musevbc.dll을 호출한다
# (퍼블리시/빌드 시 자동으로 복사됨). .frm 옆의 .vbp가 있으면
# 프로젝트 단위로, 없으면 폼 단독으로 컴파일한다.
# 통합 IDE (Windows + .NET 10 Desktop Runtime에서 실행):
# Visual Studio 2026: compiler\MuseVB.slnx를 열고 MuseVB.IDE를 빌드하면
# 32비트/64비트 IDE가 함께 만들어진다
# (src\MuseVB.IDE\bin\<구성>\ide\win-x86 + ide\win-x64, 런처 포함).
# 프로젝트는 런처로 여는 것이 기본이다: 32비트 OCX 프로젝트는
# win-x86 IDE, 64비트 OCX만 쓰는 프로젝트와 일반 프로젝트는
# win-x64 IDE가 자동으로 열린다(열 때 publish하지 않는다).
# 인자 없이 런처를 실행하면 32비트 IDE가 먼저 열린다(대부분의
# VB6 OCX 예제가 32비트라서; 32비트 런타임이 없으면 64비트
# IDE로 대신 열린다). VS2026에서 MuseVB.IDE를 F5로 실행해도
# 기본은 32비트 IDE다(PlatformTarget=x86; 32비트 .NET 10
# Desktop Runtime 필요, 한 번만 64비트로 실행하려면
# -p:PlatformTarget=x64). IDE 제목 표시줄에 (32비트)/(64비트)가
# 표시되고, 다른 비트수 IDE가 필요한 프로젝트를 열면 묻지
# 않고 자동으로 전환한다(MuseVB_NO_AUTO_RELAUNCH=1이면 묻는다).
# .vbp 파일을 IDE 창에 끌어다 놓아도 열린다.
src\MuseVB.IDE\bin\Debug\ide\MuseVB.Launcher.exe ..\examples\01-Calculator\Calculator.vbp
# 명령줄 publish도 그대로 된다:
dotnet publish src/MuseVB.IDE -c Release -r win-x64 --self-contained false -o publish/ide
publish\ide\MuseVB.IDE.exe ..\examples\01-Calculator\Calculator.vbp
# 인자 없이 실행하면 새 프로젝트 대화상자가 뜬다 (Create /
# Open Existing… / Cancel — 취소하면 빈 IDE가 열린다). IDE 안에서
# 새 프로젝트 → 디자인 → 코드 → Make → 실행까지 명령줄 없이 된다.
# Source Control 메뉴에서 Git 초기화/커밋/푸시/풀도 된다.
# 배포 형태 바꾸기 (기본 framework; 나머지는 빌드 시 SDK 필요):
dotnet src/musevbc/bin/Release/net10.0/musevbc.dll ../examples/01-Calculator/Calculator.vbp /tmp/musevbout --deploy single-file
dotnet src/musevbc/bin/Release/net10.0/musevbc.dll ../examples/01-Calculator/Calculator.vbp /tmp/musevbout --deploy self-contained-compressed
# 설치 패키지 (OCX 등록 포함; 단일 <Name>-Setup.exe도 생성):
dotnet src/musevbc/bin/Release/net10.0/musevbc.dll Project1.vbp bin --setup
# IDE: Build > Make Setup Package… (상세: DEPLOYMENT.md)
# IDE 프로젝트 속성에서 고르면 .vbp에 MuseVBDeploy=<모드>로 저장된다.
# 릴리스 패키지:
./package-release.sh        # release/MuseVB-v0.2.0-win-x64.zip
```

생성된 C# 등 중간 산출물은 프로젝트 옆 `obj/` 폴더에 들어가고,
출력 폴더(`bin/`)에는 실행에 필요한 파일만 남는다 (단일 파일
배포도 exe 하나만 남는다). 생성 코드를 출력 폴더에서 보고
싶으면 프로젝트 속성의 "Keep generated C#" 옵션
(`MuseVBKeepGenerated=1`)이나 `musevbc --keep-generated`를 쓴다.
`InitializeComponent`는 .frm 값을 그대로 대입한다 (좌표는
twips, 색상은 OLE 정수 — 변환은 래퍼가 한다).

## ADO 데이터베이스 (ADODB, MS-SQL)

참조 추가 없이 VB6식 ADO를 그대로 쓴다 (`adOpenStatic` 등 ADO
상수도 내장):

```vb
Dim cn As New ADODB.Connection
cn.Open "Provider=SQLOLEDB;Data Source=.;Initial Catalog=pubs;" & _
        "Integrated Security=SSPI"
Dim rs As New ADODB.Recordset
rs.Open "SELECT * FROM authors", cn, adOpenStatic, adLockOptimistic
Do While Not rs.EOF
    Debug.Print rs.Fields("au_lname").Value
    rs.MoveNext
Loop
rs.AddNew
rs.Fields("au_lname").Value = "Newman"
rs.Update
Set DataGrid1.DataSource = rs
```

- Connection: `Open`(연결 문자열 번역: Provider=SQLOLEDB 제거,
  Data Source→Server, Initial Catalog→Database, SSPI→통합 인증,
  ADO 기본값대로 Encrypt=False), `Execute`→Recordset, `Close`,
  `State`, `BeginTrans`/`CommitTrans`/`RollbackTrans`, `Errors`.
- Recordset: `Open(sql, cn, cursorType, lockType)`, `EOF`/`BOF`,
  `MoveNext`/`MovePrevious`/`MoveFirst`/`MoveLast`/`Move`,
  `Fields(이름/번호).Value`, `RecordCount`, `AbsolutePosition`,
  `AddNew`/`Update`/`CancelUpdate`/`Delete`, `Requery`, `Close`,
  `GetString`. 결과 전체를 메모리에 올리는 클라이언트 커서라
  커서 종류와 무관하게 뒤로 이동/개수가 정확하다. 편집은
  SELECT의 FROM 테이블로 INSERT/UPDATE/DELETE를 생성한다
  (조인/서브쿼리는 수정 불가 오류; UPDATE/DELETE의 WHERE는
  원래 행 전체 값 비교 — 낙관적 동시성).
- Command/Parameters: `CommandText`, `CreateParameter`,
  `Parameters.Append`, `?` 자리표시자, `adCmdStoredProc`
  (프로시저 이름 + 이름 바인딩), `Execute`.
- **Data 도구상자 컴포넌트**: 코드 선언 대신 디자이너에서
  폼에 올려 쓰는 방식도 된다. Toolbox Data 그룹의
  `AdoConnection`/`AdoRecordset`/`AdoCommand`는 컴포넌트
  트레이에 놓이는 비주얼 아닌 컴포넌트로, Object Inspector에서
  `ConnectionString`(연결 문자열 빌더 대화상자 제공)/`Provider`/
  `Source`/`CommandText`/`CursorType`/`LockType` 등을 디자인
  타임에 설정한다. `Recordset1.ActiveConnection = Connection1`,
  `DataGrid1.DataSource = Recordset1` 같은 연결은 컴포넌트
  이름으로 저장되고, 그리드는 레코드셋이 열릴 때 자동으로
  바인딩된다(스냅샷). 코드에서는 ADODB 변수와 똑같이
  `Connection1.Open`, `Recordset1.Open`(인자 없이 디자인 타임
  Source/ActiveConnection 사용), `Recordset1.Fields(...)`로
  쓰고, `Connection1_ConnectComplete`/`Recordset1_MoveComplete`
  같은 ADO 이벤트 핸들러도 연결된다. `DataGridView`도 Data
  그룹에 있으며 DataGrid와 같은 그리드다. 잘못된
  ActiveConnection/DataSource 참조(없는 컴포넌트/다른 타입)는
  컴파일 오류다.
- 백엔드는 Microsoft.Data.SqlClient. MuseVB.Runtime에는 컴파일
  참조가 없고 실행 시 bin 폴더에서 로드한다. ADODB를 쓴
  프로젝트만 Make가 생성 publish 프로젝트에 SqlClient NuGet
  패키지를 추가해 bin에 함께 넣는다 (프레임워크 모드 포함;
  측정 +약 6.2MB/30파일, `DEPLOYMENT.md`). DB를 안 쓰는
  프로그램은 크기가 변하지 않는다.
- 오류는 ADO 번호로 `Err.Number`에 온다 (SQL 오류
  -2147217900, 필드 없음 -2146825023 등), `cn.Errors`에도 쌓인다.
- 한계: `Execute`의 RecordsAffected ByRef 인자, 비동기,
  `Filter`/`Sort`, DataGrid 편집의 Recordset 반영(스냅샷 바인딩),
  ODBC DSN/Access 등 MS-SQL 외 공급자는 미지원.
- 샘플: `samples/11-Database` (pubs authors, Data 컴포넌트
  방식). 실제 MS-SQL 검증은 `WINDOWS-CHECKLIST.md` 항목.

## CommonDialog (MSComDlg.CommonDialog shim)

VB6 `MSComDlg.CommonDialog` (COMDLG32.OCX)는 내장 shim으로
구현한다. `.frm`의 `Begin MSComDlg.CommonDialog`과 `.vbp`의
`Object={F9043C85-…}#1.2#0; COMDLG32.OCX` 참조는 그대로
보존되지만 OCX 파일·등록·32비트 프로세스가 필요 없고,
made exe는 win-x64를 유지한다. Toolbox Dialogs 그룹에도
CommonDialog가 있어 트레이 컴포넌트로 놓을 수 있다.

- 메서드: `ShowOpen`/`ShowSave`/`ShowColor`/`ShowFont`/
  `ShowPrinter`/`ShowHelp`, `Action` 1..6.
- 속성: `FileName`/`FileTitle`/`Filter`/`FilterIndex`/
  `DefaultExt`/`InitDir`/`DialogTitle`/`Flags`/`CancelError`/
  `Color`/`FontName`/`FontSize`/`FontBold` 등, `Min`/`Max`,
  `Copies`/`FromPage`/`ToPage`/`PrinterDefault`/`Orientation`/
  `PaperSize`, `HelpFile`/`HelpCommand`/`HelpContext`/`HelpKey`.
- `cdl*` 상수 내장 (`cdlOFNFileMustExist`, `cdlCCFullOpen`,
  `cdlCFEffects`, `cdlPDPrintSetup`, `cdlCancel` 등).
- `CancelError=True`에서 취소하면 VB6처럼 오류 32755.
- 한계: `hDC`는 0 (WinForms 인쇄는 raw DC를 주지 않음),
  훅/템플릿 Flags는 무시, `PrinterDefault`는 저장만 되고
  기본 프린터 변경은 하지 않는다.
- 샘플: `samples/12-CommonDialog`.

## 하이브리드 H1 — VB6 문법 + .NET 타입 (2026-12-14)

설계는 `MuseVB-HYBRID-DESIGN.md`. 최상위 원칙: 기존 VB6 소스는
수정 없이 같은 의미로 컴파일되고, .NET 문법은 파일/프로시저
단위 opt-in이다. H1(타입·Imports) 구현 완료.

```vb
Imports System.Collections.Generic
Imports System.IO

Dim names As New List(Of String)
names.Add "철수"
Dim scores As New Dictionary(Of String, Long)
scores("철수") = 90
File.WriteAllText("a.txt", names(0))
```

- `Imports <네임스페이스>` 파일 단위 선언. 이름 풀이는 기존
  심볼(지역/모듈/프로젝트 타입/내장)이 항상 .NET 타입보다
  먼저다 (shadowing). 전체 이름(`System.Math.Max`)도 된다.
- 제네릭 타입 `List(Of String)`, 중첩, 선언/파라미터/반환/
  `New T(args)`/`As New T(args)`/`TypeOf v Is List(Of String)`.
  타입 인자는 VB6 타입도 받는다: `List(Of Long)` = `List<int>`
  (기존 이름의 VB6 의미 불변). `LongLong`(64비트)/`Decimal`
  표기 추가.
- 정적 멤버(`File.ReadAllText`, `Path.Combine`), 인덱서
  (`list(0)`, `map("key")`), `For Each` .NET 컬렉션 순회,
  `Dim x As T = <expr>` 초기화, 문장 호출 괄호 허용
  (`File.WriteAllText("a", "b")`).
- Variant에 .NET 객체를 담고 멤버 호출, `VarType` = vbObject(9).
  Variant → .NET 타입 대입에서 Null은 오류 94, Empty는 기본값.
- 새 키워드(`Imports`, `Of`)는 문맥 키워드라 기존 식별자로
  계속 쓸 수 있다. 허용 목록은 기존과 같다 (`System.*` +
  명시 참조 어셈블리). 없는 타입/제네릭은 명확한 컴파일 오류.
- 문법 원본은 `src/MuseVB.Compiler.Core/Grammar/VB6.g4`로 이관,
  생성 파서는 체크인 (Windows 빌드에 Java 불필요).
- 샘플: `samples/13-Hybrid`.
- 한계: `Try/Catch`·`Using`·문자열 보간은 H2, .NET 이벤트
  `WithEvents`·람다는 H3, 제네릭 타입 선언/Async는 H4.
  식 문맥의 ByRef/Out 인자(`Debug.Print map.TryGetValue(k, v)`)는
  쓰기 되돌림이 없고, 대입/문장 문맥에서만 되돌린다.

## 합격 검사

```bash
./run-conformance.sh
```

- 적합성 320/320 (언어 코어 + 오류 처리/파일/클래스/DotNet + ADO 9케이스 +
  하이브리드 H1 15케이스 + 콜론 문장 구분자 2케이스 +
  ERP 관용구 감사 Phase6 36케이스(Mid 문장형/LSet·RSet/IsMissing/
  이름 있는 인자/GoSub·행번호/Static/고정 길이 문자열/Declare/
  Collection/기본 속성/Random·Binary 파일/DefInt/타입 접미사 등) +
  인터프리터 스펙 이식 1차 Phase3 58케이스(Operator 99행 +
  BuiltInFunctions 110행 묶음) + 2차 Phase4 88케이스(언어·.NET
  나머지 행 + Null 산술 전파/오류 94)). 스펙 522행 대비 커버리지는
  `CONFORMANCE-COVERAGE.md` 참조.
- 샘플 10/10 헤드리스 동작 (폼 코드는 `VBControl` 스텁 위에서 실행).
- WinFormsCheck 48/48: 샘플 .frm 11개 + 합성 폼의 파싱→직렬화→재파싱
  왕복 (디자이너 구간 바이트 수준 일치), 샘플 10/10 WinForms 컴파일,
  전 컨트롤 합성 폼 컴파일, apphost 패치 검증,
  실제 ActiveX 호스팅(픽스처 타입 라이브러리 모델 → 생성 래퍼가
  MuseVB.WinForms에 대해 컴파일, 타입 있는 속성/메서드/이벤트 연결,
  .frx 속성 가방/OleObjectBlob, PE 비트수 + win-x86/win-x64 결정,
  혼합 비트수 오류, 모델 없을 때 플레이스홀더+경고),
  Data 도구상자 컴포넌트(AdoConnection/Recordset/Command +
  DataGrid/DataGridView DataSource 연결, ADO 이벤트, 잘못된
  참조 컴파일 오류), CommonDialog shim(MSComDlg.CommonDialog →
  내장 VbCommonDialog, cdl* 상수, win-x64 유지),
  배포 publish의 WFO1000 오류 방지와 win-x86
  self-contained-single-file exe 구조(번들 뒤 섹션 append 없음).
- DesignerCheck 83/83: 샘플 .frm 11개를 디자이너 세션으로 열어 저장하면
  파일 바이트 단위 동일, 팔레트 추가(유일 이름)/이동·크기(그리드 스냅)/
  다중 선택·정렬/z-order/복제·삭제/실행 취소/이름 변경(코드 참조·핸들러
  동시 변경)/타입 있는 속성 편집, 편집한 샘플의 WinForms 재컴파일,
  핸들러 스텁 생성(컨트롤 배열 Index 포함), musevbc 명령 구성,
  폼 Icon 행/MuseVBIcon 왕복·가져오기·누락/깨짐 플레이스홀더·
  레거시 .frx Icon 교체·생성 코드/임베디드 리소스,
  Dock/Anchors(레이아웃 수학 z-order/Fill, 앵커 크기 수학,
  인스펙터 행/저장/회색 처리, 세션 재배치, .frm 왕복+코드생성),
  도구상자 그룹 순서(Custom이 Standard 바로 아래),
  OCX 타입 라이브러리 모델 → Object Inspector 행/이벤트 서명/
  핸들러 스텁, 도구상자 아이콘(전 기본 항목 글리프 대응, DPI
  픽셀 크기, 커스텀/OCX 생성 타일 폴백, 검색 필터,
  ToolboxBitmapAttribute 매니페스트 추출, OCX PE 아이콘/비트맵
  리소스 추출, 우클릭 메뉴 모델/수명/디스패치 전 항목,
  OCX 동사 매핑(-7 자체 디자이너 우선), 속성 페이지 스냅샷
  동기화(바뀐 값만, 적용 실패 속성·블롭 캡처 실패 반복
  방지), 이동 십자 커서 통일(종류×창 구조×선택 상태 행렬,
  기하학적 히트 후보 선택, 디자인/런타임 구분 라우팅),
  VB6식 도구상자 배치(도구 선택 상태/그린 사각형·클릭 기본
  크기/더블클릭 중앙 배치/트레이·메뉴·자식 항목·OCX·커스텀
  분류와 그린 크기 저장), 도구상자 그룹 접기/펴기(검색 중
  강제 펼침, 영속 형태 정규화).
- 크기 (프레임워크 종속): exe(apphost+버전+기본 아이콘 리소스)
  198,144 bytes, Calculator dll 8,192 bytes,
  `MuseVB.Runtime.dll` 58,368 bytes, `MuseVB.WinForms.dll`
  67,584 bytes. Calculator 전체 333,319 bytes
  (6개 파일, 2026-12-13 아이콘 포함 재측정; 기본 아이콘이
  약 36KB를 차지한다). 배포 옵션별 크기표는
  `DEPLOYMENT.md`.
  인터프리터 AOT exe 35MB와 비교하면 1% 미만이다.
- 디자이너 크기 (win-x64 프레임워크 종속 퍼블리시): exe(apphost)
  162,304 bytes + `MuseVB.Designer.dll` 56,832 + `MuseVB.Designer.Core.dll`
  54,272. 폴더 전체는 약 11.4MB인데 대부분 Roslyn(9.7MB, 컴파일러
  코어 참조 때문)이다.
- IdeCheck 104/104: 샘플 .vbp 파싱→직렬화 바이트 동일 + 모르는 키
  보존, 새 프로젝트 템플릿 WinForms 컴파일, 폼/모듈/클래스 추가·
  삭제·이름 변경(파일+.vbp+Attribute 동시), 시작 폼/프로젝트 속성,
  Save All 후 재열기, 토크나이저(무손실, 겹따옴표 문자열, &H),
  프로시저 스캐너(개체/이벤트 분리), 찾기/바꾸기, 빌드 출력 파싱
  (파서 오류/단일 오류/생성 C# 오류 + 프로젝트 파일 해석), 최근
  프로젝트, 빌드 명령 구성, 배포 모드 이름/publish 인자/임시
  프로젝트 생성, `MuseVBDeploy=` .vbp 키 왕복과 `--deploy` 빌드 명령,
  시작 취소(빈 IDE)/기존 프로젝트 열기·누락 파일 메시지/덮어쓰기
  결정, 출력 배치(obj/ 중간 산출물, bin/ 실행 파일만, 실제 musevbc
  Make 실행으로 확인), Git 상태 파싱/.gitignore/명령 구성/임시
  저장소 초기화·상태·커밋, 외부 참조(아래) 왕복/카탈로그/컴파일,
  exe 버전 리소스 스탬프(framework apphost/single-file, PE 파싱
  으로 전 필드 검증), 아이콘(.ico 파싱/검증, PE 아이콘 스탬프
  + 버전/manifest/번들 보존, MuseVBIcon .vbp 왕복/가져오기,
  musevbc Make의 프로젝트/시작 폼/기본 아이콘 우선순위와 누락
  오류, single-file·IDE publish exe 아이콘 PE 파싱 검증),
  인코딩/줄바꿈(UTF-8 BOM/UTF-8/CP949/UTF-16 감지, CP949 바이트
  왕복, CRLF/LF 지배값 감지, CP949/CRLF 레거시 프로젝트 저장
  보존+명시적 변환, 새 파일 기본값), 캐럿 수학(탭 스톱 포함)과
  상태 표시줄 세그먼트, 등록된 COM 카탈로그(컨트롤 판정/비트수
  병합/검색 필터/건너뜀)와 등록 항목 추가(Object=/Reference=
  줄, 중복 방지, .vbp 왕복), 참조 대화상자 스테이징(탭 전환/
  필터에도 체크 유지, 재열기 미리 채움, OK 원자 적용/Cancel
  무변경, 도구상자 반영·영속·제거 전 구간), 참조 컨트롤 전체
  기능(숨은 멤버/열거형/배열/선택 파라미터/ByRef/늦은 바인딩),
  x86 IDE publish(진행 표시·캐시 재사용·오프라인), OCX
  플레이스홀더 구체적 이유와 타입 라이브러리 캐시 무효화,
  GetNames BSTR 배열 마샬링 회귀, 활성화 진단(비트수 양쪽·
  서버 경로·HRESULT)과 라이선스 키 전달, 시작 대화상자 최근
  프로젝트(없는 파일 정리·영속, 이름/위치 표시 분리), 레이아웃
  기억(패널 너비/도구상자 분할·접힌 그룹 왕복, 구 window.json
  기본값, 범위 클램프, 작은 창 맞춤).
- IDE 크기 (win-x64 프레임워크 종속 퍼블리시): 폴더 전체
  11,224,979 bytes/16개 파일, 대부분 Roslyn(9,727,568 bytes).
  5단계에서 Release PDB를 제거했다 (11,600,519/23개에서 감소).
- Linux에서는 컴파일+크기+헤드리스 코어까지만 검증된다. 실제 창 실행
  확인(샘플 exe, 디자이너/IDE GUI)은 Windows에서 해야 한다
  (3·4단계 합격 기준의 남은 부분).

## 5단계 범위 (배포와 다듬기)

- **배포 형태 5종**: `framework`(기본, 295KB, .NET 10 Desktop
  Runtime 필요, SDK 불필요), `single-file`(305KB, 파일 하나),
  `self-contained`(114MB/220개 파일), `self-contained-single-file`
  (107MB), `self-contained-compressed`(49MB). Calculator 기준
  실측값이며 전체 표와 성격 비교는 `DEPLOYMENT.md`. 기본값 아닌
  형태는 musevbc가 임시 SDK 프로젝트로 `dotnet publish`를 돌리므로
  빌드 시 SDK가 필요하다.
- **트리밍/NativeAOT 불가**: WinForms는 SDK가 NETSDK1175로
  publish 자체를 막는다 (샘플과 IDE 양쪽에서 확인).
- **IDE에서 선택**: 프로젝트 속성 대화상자의 Deployment 콤보.
  `.vbp`에 `MuseVBDeploy=<모드>` 확장 키로 저장되고, 기본값이면
  키를 쓰지 않아 .vbp가 순수 VB6 형식을 유지한다. musevbc도
  `--deploy` 플래그와 .vbp 키를 모두 읽는다.
- **IDE 다듬기**: Release PDB 제거, 단일 파일 publish 시 musevbc 옆
  런타임 dll 복사, `PublishSingleFile` 속성이 musevbc 하위 빌드로
  새는 문제 수정.
- **릴리스 패키지**: `package-release.sh`/`.ps1`이 IDE+musevbc+
  샘플 10개+문서를 `MuseVB-v0.2.0-win-x64.zip`으로 묶는다.
- **결정 지점 (사용자 몫)**: 기본 배포 형태. 현재 기본값은
  framework이며, 추천과 근거는 `DEPLOYMENT.md` 마지막 절.
- Windows 실행 검증은 `WINDOWS-CHECKLIST.md`로 통합했다.

## Windows 첫 테스트 수정 + Git 연동 v1 (2026-12-13)

- **시작 취소**: 새 프로젝트 대화상자를 취소하면 프로그램이
  종료되지 않고 빈 IDE가 열린다. File 메뉴에서 New/Open/Recent를
  쓸 수 있고, 빈 IDE를 닫으면 정상 종료된다.
- **기존 프로젝트 열기**: File ▸ Open Project…(Ctrl+O)와 새
  프로젝트 대화상자의 "Open Existing…" 버튼. `.vbp`가 참조하는
  파일이 없으면 누락 파일 목록을 보여준다. 같은 이름의 프로젝트가
  이미 있는 폴더에 새로 만들면 덮어쓸지 묻고, 취소하면 기존
  파일은 그대로다.
- **도구상자**: 오른쪽 Toolbox(컴포넌트 팔레트)+Object Inspector가
  기본으로 항상 보인다 (View ▸ Toolbox, Ctrl+Alt+X로 토글).
  디자인 탭이 아닐 때는 팔레트가 비활성화되고 안내 문구가 뜬다.
  예전에는 디자인 탭에서만 패널이 보여서 도구상자가 없는 것처럼
  보였다. 모든 항목은 글자 앞에 자기 아이콘이 있다 (VB/델파이/C#
  폼 디자이너처럼): 기본 컨트롤은 벡터 글리프를 DPI 픽셀 크기로
  직접 그려 150%/200%에서도 선명하고, 참조로 불러온 .NET 컨트롤은
  원래 `ToolboxBitmapAttribute` 비트맵을, OCX는 .ocx 안의
  아이콘/비트맵 리소스를 추출해 보여준다. 원래 아이콘이 없으면
  이름 이니셜 타일을 생성한다 (빈칸 없음). 상단 검색으로
  이름/타입/그룹 필터링이 된다. Data 그룹에는
  AdoConnection/AdoRecordset/AdoCommand(컴포넌트 트레이)와
  DataGridView가 있다 (ADO 절 참조).
- **출력 폴더**: 중간 산출물(생성 C#, 배포 publish 임시 프로젝트)은
  프로젝트 옆 `obj/`에, `bin/`에는 실행 파일만 남는다. 예전
  musevbc가 bin에 남긴 생성 .cs는 다음 빌드 때 정리된다 (손으로 쓴
  .cs는 지우지 않는다). ExeName이 다르면 exe를 복사하지 않고
  이름을 바꿔 중복 exe가 남지 않는다.
- **버전 정보** (VB6 Make 탭): 프로젝트 속성에서 파일 설명/회사/
  제품 이름/저작권/상표/코멘트, 파일 버전(Major.Minor.Revision),
  제품 버전을 편집한다. .vbp에는 VB6 키(MajorVer/MinorVer/
  RevisionVer, VersionCompanyName 등)로 저장돼 VB6 프로젝트 값을
  그대로 이어받는다. 제품 버전은 MuseVBProductVersion 확장 키.
  "빌드할 때마다 자동 증가"를 켜면(MuseVBAutoIncrementVersion=1)
  성공한 Make/Build마다 Revision이 1씩 올라 exe에 반영되고
  .vbp가 갱신된다 (1.0.0 → 1.0.1 → …; 실패한 빌드는 올리지
  않는다). 버전 정보는 어셈블리 속성으로 생성 C#에 들어가고,
  Win32 VERSIONINFO 리소스로 exe 자체에도 직접 스탬프된다
  (`PeVersionResource.cs` — 관리 코드 PE 리소스 편집기).
  framework 모드의 apphost 템플릿에는 리소스 디렉터리가 없어
  예전에는 Project1.exe 파일 속성이 비어 있었고(2026-12-13
  Windows 테스트에서 발견), 지금은 모든 배포 형태
  (framework/single-file/self-contained 계열)의 exe 파일 속성
  > 자세히에 파일 설명/파일 버전/제품 이름/제품 버전/저작권/
  회사가 표시된다. InternalName/OriginalFilename은 ExeName
  변경 후의 최종 exe 이름이다. 버전 키가 없는 프로젝트는
  VB6 기본값 1.0.0으로 스탬프된다. 옆의 dll도 같은 정보를
  가진다. manifest 등 기존 리소스와 single-file 번들
  오버레이는 보존된다.
- **Git 연동 v1**: 시스템 git CLI 사용 (무거운 라이브러리 없음).
  프로젝트 폴더가 저장소 안이면 상태 표시줄에 브랜치+변경 수,
  탐색기 파일에 `[M]`/`[?]`/`[A]` 마커가 뜬다. Source Control
  메뉴: Initialize Repository(git init + bin/obj 제외 .gitignore),
  Commit…(프로젝트 폴더 전체 스테이지 + 메시지), Push/Pull
  (원격이 있을 때; Pull은 fast-forward만). git이 없으면 설치
  안내 메시지가 뜬다. 충돌 해결 UI와 히스토리 그래프는 v1에 없다.

## 4단계 범위 (통합 IDE)

델파이식 작업 흐름(디자이너와 코드가 한 도구에서 맞물림)을 현대
트렌드의 생김새로 구현한다. VB6 IDE 복제가 아니다.

- **코어/셸 분리**: `MuseVB.IDE.Core`(순수 net10.0)가 프로젝트 상태
  전체를 가진다 — `.vbp` 모델(모르는 줄 보존, 샘플 왕복 바이트
  동일), 프로젝트 세션(폼/모듈/클래스 추가·삭제·이름 변경, 시작 폼,
  프로젝트 이름/exe 이름, 더티 추적, Save All), 새 프로젝트 템플릿
  (Standard EXE: Label+CommandButton+MsgBox 핸들러), VB6 토크나이저,
  프로시저 스캐너, 찾기/바꾸기, musevbc 빌드 명령 구성·실행·오류 목록
  파싱, 최근 프로젝트. Linux에서 전부 테스트된다 (IdeCheck).
  파서 오류는 `{모듈}: line {줄}:{열} {메시지}` 형식이라 오류 목록에서
  파일/줄로 점프할 수 있다.
- **디자이너 UI 공유**: 3단계 디자이너의 캔버스/팔레트/Object
  Inspector/테마를 `MuseVB.Designer.UI` 라이브러리로 추출해 단독
  디자이너와 통합 IDE가 같은 코드를 쓴다.
- **IDE 셸** (`MuseVB.IDE`): 프로젝트 탐색기(Forms/Modules/Classes,
  더티 *, 시작 폼 ▶, 컨텍스트 메뉴), 문서 탭(폼은 디자인/코드 탭
  F7/Shift+F7 전환), 오른쪽 Toolbox+Object Inspector(항상 표시, View에서 토글),
  하단 출력/오류 목록(더블클릭으로 파일/줄 점프), 문서 탭 하단
  문서 상태 표시줄 + IDE 상태 표시줄(메시지/Git). 창 위치/크기·
  최대화와 함께 탐색기/오른쪽 패널 너비, Toolbox/인스펙터 분할,
  출력 패널 높이, Toolbox 표시 여부, 접힌 도구상자 그룹을
  기억해 다음 실행에 그대로 복원한다(작은 화면에서는 문서
  영역을 남기고 클램프).
- **코드 편집기**: 자체 RichTextBox 편집기 (무거운 편집기 의존성
  없음 — AvalonEdit은 WPF 전용, ScintillaNET은 네이티브 dll).
  구문 강조(키워드/문자열/주석/숫자), 줄 번호 거터, Tab 들여쓰기·
  자동 들여쓰기, 찾기/바꾸기(Ctrl+F/H), 줄 이동(Ctrl+G),
  개체/프로시저 드롭다운(VB6/델파이식 — 이벤트 선택 시 핸들러 스텁
  생성 후 점프). 디자이너 더블클릭도 같은 경로로 코드 탭에 점프한다.
- **상태 표시줄**: 문서 정보는 IDE 전체 바가 아니라 폼/코드 탭
  영역 하단의 문서 상태 표시줄에 있다 (왼쪽 문서 이름, 오른쪽
  VS Code식 세그먼트). IDE 전체 바에는 메시지+Git 브랜치/변경
  수만 남는다. 문서 바 세그먼트: `Ln x, Col y`(선택 시
  `(n selected)`, 열은 탭 스톱 4 기준
  시각 열), Insert/Overwrite(Insert 키 토글, 실제로 덮어쓰기
  동작; 세그먼트 클릭으로도 토글), 줄바꿈 CRLF/LF, 인코딩
  (UTF-8/UTF-8 BOM/ANSI (CP949)/UTF-16), 언어 VB6가 표시되고
  문서/탭 전환을 따라간다. 디자인 탭에서는 캐럿 자리에 선택한
  컨트롤 요약이 뜨고 인코딩/줄바꿈은 그대로 보인다. 인코딩과
  줄바꿈은 파일 열 때 감지해 저장 시 보존한다 — CP949/CRLF
  레거시 VB6 파일을 열어 저장해도 조용히 UTF-8로 바뀌지 않는다
  (.vbp 포함, musevbc도 CP949 소스를 읽어 컴파일한다). 변환은
  세그먼트 클릭 메뉴로 명시적으로만 하며 저장 시 적용되고 그전까지
  더티로 표시된다. CP949로 변환할 수 없는 문자가 있으면 변환을
  거부하고 문자를 보여 준다(조용한 손실 없음). 새 파일 기본값은
  UTF-8 + CRLF. 혼합 줄바꿈 파일은 지배적인 쪽으로 표시되고
  저장 시 그쪽으로 통일된다.
- **Build/Make/Run**: Save All 후 musevbc 한 번이 전부다. Standalone
  런타임, 수동 퍼블리시 단계가 없다. F5 실행, Ctrl+Shift+B 빌드,
  Make는 폴더를 골라 exe를 만들고 경로/크기를 보고한다
  (ExeName이 다르면 그 이름으로 변경). 시작/새 프로젝트
  대화상자는 최근 프로젝트 목록(클릭/더블클릭으로 바로 열기,
  없는 파일은 목록에서 제거)과 새 프로젝트 만들기를 함께
  보여준다. 최근 프로젝트 메뉴, 프로젝트 속성 대화상자,
  더티 확인.
  PerMonitorV2 DPI.
- 범위 밖: 디버거, 코드 완성/리팩터링, 찾기 전체 파일, 플러그인,
  OCX/COM — 로드맵대로 분리한다.

## 3단계 B 범위 (폼 디자이너)

호환되는 것은 `.frm` 저장 형식과 생성 코드이고, 도구 UI는 VB6 IDE
복제가 아니라 현대적인 디자이너다. 델파이의 컴포넌트 팔레트와
Object Inspector를 빌려 왔다.

- **코어/셸 분리**: `MuseVB.Designer.Core`(순수 net10.0)는 세션 상태
  전체를 가진다 — 열기/저장(코드 구간 원문 보존), 단일·다중 선택,
  팔레트 추가(VB6식 유일 이름 Command1…, 기본 크기/위치, 컨테이너·
  메뉴 중첩), 삭제/복제, 이동·크기(twips, 120 twips 그리드 스냅),
  정렬, z-order, 스냅샷 실행 취소/다시 실행, 더티 추적, 이름 변경 시
  코드 참조와 `<이름>_이벤트` 핸들러 동시 변경, 이벤트 핸들러 스텁
  생성, musevbc 컴파일 명령 구성·실행. WinForms 의존이 없어 Linux에서
  전부 테스트된다 (DesignerCheck).
- **팔레트**: Standard(Label/TextBox/CommandButton/CheckBox/
  OptionButton/ComboBox/ListBox/Frame/PictureBox/Timer/HScrollBar/
  VScrollBar) + Additional(Menu/DataGrid/Shape/Line/Image) +
  .NET(TreeView/ListView/TabControl/TabPage/DateTimePicker/
  NumericUpDown/RichTextBox/ProgressBar/TrackBar/MonthCalendar/
  SplitContainer/ToolStrip/ToolStripButton/StatusStrip/StatusLabel/
  NotifyIcon) + Dialogs(OpenFileDialog/SaveFileDialog/
  FolderBrowserDialog/ColorDialog/FontDialog) +
  Data(AdoConnection/AdoRecordset/AdoCommand/DataGridView).
  VB6식 배치: 항목을 클릭하면 도구만 선택되고(맨 위 Pointer가
  선택 도구), 폼 위를 드래그해 위치·크기를 그리거나 클릭해
  기본 크기로 놓는다. 항목 더블클릭은 기본 크기로 중앙 배치,
  Esc/우클릭/Pointer는 선택 취소, 배치 후에는 Pointer로
  복귀한다. 캔버스로 드래그-드롭도 된다. 그룹 헤더를 클릭하면
  접히고/펴지며(검색 중에는 결과 그룹이 항상 펴짐) IDE가 그
  상태를 기억한다. 트레이 컴포넌트·메뉴·TabPage/스트립 항목은
  폼/트레이/부모를 클릭해 놓고, OCX·커스텀 컨트롤도 같은
  방식으로 그려 배치한다. 코드생성이 매핑하는 컨트롤만
  제공하므로 디자이너가 만든 폼은 항상 컴파일된다.
- **.NET 컨트롤 저장 형식**: `Begin MuseVB.TreeView …` 같은 MuseVB 확장
  타입으로 .frm에 저장되고 바이트 단위로 왕복한다 (순수 VB6는 이
  블록을 열 수 없고, 나머지 파일은 VB6 형식 그대로다). TabControl은
  TabPage 2개, SplitContainer는 SplitterPanel 2개와 함께 생기고,
  ToolStripButton/StatusLabel은 스트립 블록 안에 중첩된다.
  NotifyIcon과 대화상자, Data 그룹의 ADO 컴포넌트
  (MuseVB.AdoConnection 등)는 비주얼 컴포넌트로 폼 아래 컴포넌트
  트레이에 표시되고 Left/Top은 트레이 좌표다. 코드에서는
  `TreeView1.Nodes.Add "root"`, `dlg.ShowDialog() = 1`(1=OK)처럼
  .NET API를 그대로 쓴다. 이벤트 핸들러 이름은 WinForms 이벤트
  이름 그대로다 (`TreeView1_AfterSelect`).
- **캔버스**: 폼과 컨트롤을 실제 `MuseVB.WinForms` 래퍼 컨트롤로 그려
  디자인 화면 ≈ 실행 화면. 선택 프레임+8방향 핸들, 드래그 이동/크기
  조절, 그리드 점 + 정렬 가이드선, 고무줄 다중 선택, 줌(50–200%),
  메뉴는 메뉴바 스트립, 타이머는 자리표시자. 더블클릭하면 기본 이벤트
  핸들러 스텁을 만들고 코드 뷰어를 연다.
- **Object Inspector** (델파이/VS식 현대 디자인): 헤더에 선택한
  컴포넌트 이름+타입, 개체 선택 콤보, 속성·이벤트 검색, Properties/
  Events 탭. 속성은 Layout/Appearance/Behavior/Data/Misc 카테고리로
  묶여 접을 수 있고, 명시적으로 설정된 값은 굵게 표시된다.
  편집기: 불리언·열거형 콤보, 숫자 스핀, 색상 스와치+더블클릭
  색상 대화상자, Font 행 더블클릭 폰트 대화상자. 값 형식은 VB6
  그대로: True/False, `&H00BBGGRR&`, `#RRGGBB`, `vbRed`, 열거형
  이름, 폰트는 `Segoe UI, 9, Bold` 형식 텍스트로도 편집된다.
  Events 탭(핸들러 존재 표시, 더블클릭으로 스텁 생성).
- **Dock/Anchors** (델파이/VS식, 모든 비주얼 컨트롤): Object
  Inspector Layout 카테고리에 Dock 콤보(None/Top/Bottom/Left/
  Right/Fill)와 +/-로 접히는 Anchors 행(펼치면 Top/Bottom/Left/
  Right 체크박스 하위 행, 접힌 상태 요약 `[Top, Left]`, 기본값
  Top+Left)이 있다. 캔버스가 실시간으로 따른다 — Dock된 컨트롤은
  z-order 순서대로 가장자리에 붙고 Fill이 나머지를 차지하며, 폼/
  컨테이너 크기를 바꾸면 재배치되고, Dock된 컨트롤은 드래그 이동이
  안 되고(선택만, 다시 도킹은 인스펙터에서) 자유로운 쪽 변으로만
  크기를 바꿀 수 있다(Fill은 핸들 없음). Anchors는 부모 크기
  변경 시 반대쪽 변이 함께 있으면 늘어나고, 한쪽만 있으면 따라
  움직이고, 없으면 절반만큼 떠다닌다(WinForms 규칙). Dock이
  설정되면 Anchors는 무시되며(WinForms 규칙) 인스펙터에서 회색+
  힌트로 표시된다. 저장 형식은 MuseVB 확장 줄 `MuseVBDock = 1  'Top`,
  `MuseVBAnchors = 13  'Top, Left, Right`(WinForms DockStyle/
  AnchorStyles 숫자)이며 기본값(None, Top+Left)은 줄을 쓰지 않아
  순수 VB6 .frm은 바이트 그대로다. ToolStrip/StatusStrip은 기존
  `Dock =` 줄을 그대로 쓴다. 코드생성은 WinForms Dock/Anchor를
  다른 속성 뒤에 설정한다. 폼 자체·메뉴·Timer·스트립 항목·
  TabPage/SplitterPanel·트레이 컴포넌트에는 없다. 제한: 드래그로
  다시 도킹하기(VS식)는 없고, SplitterPanel 안 자식은 디자이너에서
  재배치되지 않으며(패널 크기를 모델이 모름), TabPage 클라이언트
  높이는 헤더 360 twips로 근사한다.
- **툴바/메뉴**: New/Open/Save, Undo/Redo, Duplicate/Delete,
  Bring to Front/Send to Back, Compile(Ctrl+Shift+B)/Run(F5),
  Snap 토글, Zoom. 컴파일 출력은 하단 출력 창에 표시되고, Run은
  만들어진 exe를 실행한다. PerMonitorV2 DPI 인식.
- 단독 디자이너에는 코드 편집기 본체(간단 코드 뷰어만)와 프로젝트
  탐색기가 없다 — 4단계 통합 IDE에 있다. `.frx` 디자인 타임 그림은
  표시하지 않는다.

## 3단계 A 범위 (.frm → WinForms)

- **.frm 모델** (`FrmModel.cs`): `Begin VB.Form ... End` 디자이너
  구간을 트리로 파싱한다. 중첩 컨테이너(Frame/PictureBox), 메뉴와
  서브메뉴, 컨트롤 배열(Index), `BeginProperty Font`, 문자열(겹따옴표),
  숫자/불리언(-1/0)/열거형, `&H` OLE 색상, `"x.frx":0000` 참조,
  `Object=` OCX 줄, 코드 구간 원문 보존. 직렬화는 VB6 레이아웃
  (3칸 들여쓰기, 속성 이름 16칸 정렬)으로 되돌리며 속성 순서를
  유지한다. 폼 디자이너(3단계 B)가 같은 모델을 편집한다.
- **컨트롤 매핑** (설계 §5): Label/TextBox/CommandButton→Button/
  ComboBox/ListBox/CheckBox(Value 0/1/2↔CheckState)/OptionButton→
  RadioButton/Frame→GroupBox/PictureBox/Image/Timer/HScrollBar/
  VScrollBar/Menu→MenuStrip+ToolStripMenuItem/DataGrid→DataGridView
  (기본)/Shape·Line(커스텀 페인트). 모르는 컨트롤 타입은 컴파일
  오류, 매핑 없는 속성은 생성 코드에 주석으로 남는다.
- **VB6 이름은 래퍼 라이브러리가 흡수한다**: 생성 폼 필드는
  `MuseVB.WinForms.Vb*` 타입이라 `Caption/Text/Value/ListIndex/
  ListCount/AddItem/RemoveItem/Clear/List(i)/Selected(i)/ItemData(i)/
  Enabled/Visible/Interval/Min/Max/SelStart/Locked/MultiLine` 등이
  사용자 코드에서 그대로 컴파일된다. `Left/Top/Width/Height`는
  twips, `BackColor/ForeColor`는 OLE 정수다. 폼도 마찬가지
  (`Me.Caption`, 맨몸 `Caption = ...`, `ScaleWidth`, `WindowState`).
- **이벤트**: `<Control>_Click/DblClick/Change(→TextChanged 등)/
  KeyPress(KeyAscii ByRef)/KeyDown/KeyUp/MouseDown/Up/Move(twips)/
  GotFocus/LostFocus`, `Form_Load→Load`, `Form_Unload/QueryUnload→
  FormClosing`(Cancel ByRef), `Form_Initialize`(생성자),
  `Form_Terminate→FormClosed`, `Timer→Tick`, 메뉴 Click, 컨트롤
  배열 핸들러 `cmd_Click(Index)`. 매핑 없는 VB6 이벤트 핸들러는
  컴파일 오류다.
- **기본 인스턴스**: `Form2.Show`, `Unload Me`, `Me.Caption` 동작.
  기본 인스턴스는 Unload 후 다음 참조에서 새로 만들어진다.
  시작 폼은 `.vbp`의 `Startup=` (없으면 첫 폼, `Startup="Sub Main"`도
  지원). `Program.Main`이 `Application.Run(StartupForm.Default)`.
- **exe 만들기**: SDK 퍼블리시 없이 Roslyn 컴파일 한 번 + apphost
  템플릿에 dll 이름/GUI 서브시스템 패치. Make가 가볍다.
- `MsgBox/InputBox`는 실제 WinForms 대화상자, `LoadPicture`/`RGB`/
  `QBColor` 지원. PictureBox/Form 그리기(Cls/Line/Circle/PSet/Point/
  Print, twips)는 영속 비트맵 표면으로 구현.

## 2단계 범위 (언어 완성)

- **오류 처리**: `On Error GoTo label / Resume Next / GoTo 0 / GoTo -1`,
  `Resume / Resume Next / Resume label`, `Err.Number/Description/
  Source/Clear/Raise`, `Error` 문. 프로시저 단위 상태 머신으로
  생성하며, VB6 오류 번호(0으로 나누기 11, 파일 없음 53 등)를 유지.
- **App 객체**: `App.Path/EXEName/Title/Major/Minor/Revision/
  ProductName/CompanyName/FileDescription/LegalCopyright/
  LegalTrademarks/Comments/hInstance/ThreadID/PrevInstance/
  LogPath/LogMode/HelpFile`, `App.StartLogging/LogEvent`
  (파일 로그만; NT 이벤트 로그 모드는 파일 로그로 처리).
  버전 문자열은 `.vbp` Version* 키에서 스탬핑된 어셈블리
  속성에서 읽는다.
- **파일 입출력**: `Open For Input/Output/Append`, `Print #`,
  `Write #`, `Input #`, `Line Input #`, `Close/Reset`, `EOF`,
  `FreeFile`. UTF-8 텍스트만. Binary/Random은 오류 54.
- **클래스**: `.cls`, `Dim As New`, `Class_Initialize`, 인스턴스
  멤버, `Property Get/Let/Set`(인덱스 속성 포함), `Implements`,
  `Event/RaiseEvent/WithEvents`, `Me`, `Is Nothing`, `TypeOf ... Is`.
- **DotNet 직접 호출**: `DotNet.Call/New/Invoke/CallGeneric`의
  문자열 리터럴 타입/멤버를 컴파일 시점에 직접 C# 호출로 생성.
  `ref/out` 쓰기 되돌림, JSON, `HttpGet/HttpPost`(동기).
  허용 목록은 `System.*`만.
- 그 외: `With...End With`, `While...Wend`, `Erase`, `Like`,
  `Option Compare`, `Randomize`, `GoTo`, `Attribute` 무시,
  모듈 수준 `Public/Private` 변수, 컨트롤 배열(헤드리스 포함).

## 외부 DLL/OCX 참조 + 도구상자 커스텀 컨트롤 (2026-12-13)

VB6/델파이처럼 프로젝트에 외부 DLL/OCX를 참조로 추가하고,
.NET 어셈블리의 WinForms 컨트롤을 도구상자에 올려 쓸 수 있다.

- 프로젝트 탐색기의 **References** 노드, Project ▸ Add Reference…,
  탐색기 우클릭에서 참조를 관리한다. 대화상자 탭:
  **.NET** (dll 찾아보기 → 어셈블리 이름/버전/타입 수 표시,
  WinForms 컨트롤 체크 → 도구상자 Custom 그룹), **COM / OCX**
  (아래 등록 목록 + 파일 찾아보기), **Current** (현재 참조
  목록/제거). 대화상자는 스테이징 방식이다: 탭을 오가거나
  검색/필터로 목록이 다시 그려져도 체크가 유지되고, 다시 열면
  이미 설정된 .NET/OCX가 미리 채워져 체크된 상태로 보인다.
  OK에서 한 번에 적용되고 Cancel은 프로젝트를 건드리지 않는다
  (체크 해제도 OK에서 제거로 적용).
- **등록된 COM/OCX 목록**: COM / OCX 탭이 Windows 레지스트리
  (HKCR CLSID/TypeLib)를 32비트(WOW6432Node, 대부분의 OCX가
  여기 있다)와 64비트 뷰 모두에서 읽어 VB6 Components 대화상자
  처럼 체크박스 목록으로 보여 준다. 이름/버전/비트수(32-bit,
  64-bit, 32/64-bit)/컨트롤 여부/파일 경로 표시, 이름·ProgID·
  경로 검색, Controls only 필터(기본 켜짐), 이미 추가된 항목은
  미리 체크된다. 체크하고 Add Checked를 누르면 찾아보기 없이
  참조가 추가되고 컨트롤은 도구상자 Custom 그룹에 들어간다
  (.vbp에는 VB6 형식 `Object={타입라이브러리 GUID}#버전#0;
  전체경로` 또는 `Reference=*\G{GUID}#...`로 저장). 목록 기준:
  컨트롤 카테고리/Control 하위 키가 있거나 서버 파일이 .ocx인
  CLSID, 그리고 타입 라이브러리. 일반 COM 클래스는 나열하지
  않고(VB6도 타입 라이브러리 단위), .NET COM-visible
  (mscoree.dll)과 서버 파일 없는 깨진 등록은 건너뛰고 개수를
  표시한다. 레지스트리 열거는 백그라운드에서 돌고, 카탈로그
  로직은 IDE.Core에서 픽스처로 헤드리스 테스트된다. 등록되지
  않은 파일은 기존처럼 Browse로 추가한다.
- .vbp 저장: VB6의 `Reference=*\G{GUID}#버전#...#경로#설명`과
  `Object={GUID}#버전#...; 파일.ocx` 줄을 파싱·보존한다 (VB6
  프로젝트를 열면 References에 그대로 보인다). MuseVB 확장은
  `MuseVBReference=libs\MyControls.dll` (.NET 어셈블리),
  `MuseVBOcx=libs\MSFLXGRD.OCX;MSFlexGrid` (OCX 등록),
  `MuseVBToolbox=libs\MyControls.dll;Acme.Controls.Gauge`
  (도구상자에 올린 컨트롤)이다.
- .NET 커스텀 컨트롤: 도구상자 Custom 그룹에서 폼에 올리면
  디자이너에 실제 컨트롤이 그려지고(수집 가능
  AssemblyLoadContext에 바이트로 로드, 파일 잠금 없음),
  Object Inspector에 타입의 속성/이벤트가 뜬다. .frm에는
  `Begin MuseVBExt.AcmeControls.Acme.Controls.Gauge Gauge1`처럼
  어셈블리+타입 이름으로 저장되고, 코드 생성은 실제 타입 필드 +
  속성 적용(문자열/숫자/bool/enum/Color) + 이벤트 연결까지 한다.
  어셈블리가 없으면 이름이 적힌 플레이스홀더로 보이고 죽지 않는다.
  코드에서는 실제 멤버를 그대로 쓴다 (`Gauge1.Value = 5`).
  단, `Caption`은 타입에 없으면 컴파일 오류다 (`Text` 사용).
- 참조한 .NET 타입은 코드에서도 쓸 수 있다. 컴파일 시 참조가
  추가되고 직접 호출로 낮춰진다 (리플렉션 아님):

  ```vb
  Debug.Print DotNet.Call("Acme.Controls.Calculator", "Add", 20, 22)
  Dim calc As Object
  Set calc = DotNet.New("Acme.Controls.Calculator")
  Debug.Print calc.Multiply(6, 7)
  ```

  허용 목록은 `System.*` + 명시적으로 참조한 어셈블리의 타입이다.
  Make 시 참조 dll이 `bin/`에 함께 복사된다.
- OCX/COM **실제 ActiveX 호스팅** (2026-12-13): 참조한 .ocx의
  타입 라이브러리는 **절대 IDE 프로세스 안에서 읽지 않는다**.
  32비트 Farpoint Spread 8.0 (OLEDB) OCX를 64비트 IDE에서
  선택하자 회복 불가능한 `ExecutionEngineException`으로 IDE가
  죽은 사고(2026-12-13) 이후, PE 헤더로 비트수를 먼저 확인하고
  타입 라이브러리는 OCX와 같은 비트수로 실행되는
  `MuseVB.TypeLibHelper` 자식 프로세스가 COM ITypeLib API로 읽어
  모델을 JSON으로 돌려준다. 헬퍼가 죽어도 IDE는 이유를 표시하고
  살아남는다(플레이스홀더). 인프로세스 폴백은 없다. 그 모델로
  (AxImp 호환 조기 바인딩 인터롭 인터페이스도 생성: `InteropGenerator`, 계약 전체는 `OCX-CONTAINER-CONTRACT.md`) coclass/기본 인터페이스
  속성·메서드/이벤트 인터페이스를 모델로 만들고, 컨트롤마다
  `Ax<이름>` 래퍼 C#를 생성해 obj/의 생성 코드에 함께 넣는다
  (publish 배포 형태도 같은 코드를 다시 컴파일한다). 래퍼는
  `MuseVB.WinForms.VbAxHost`(AxHost + IDispatch 늦은 바인딩,
  GetIDsOfNames/Invoke + 수동 VARIANT 마샬링, IConnectionPoint
  이벤트 싱크) 위의 얇은 타입 있는 파사드다: 코드에서
  `grid.Rows = 5`, `grid.TextMatrix(0, 0) = "이름"`,
  `grid.AddItem "Alpha"`가 그대로 컴파일되고, `grid_Click`,
  `grid_BeforeEdit(Row, Cancel)` 같은 OCX 이벤트가 타입 있는
  래퍼 이벤트로 연결된다(ByRef Cancel 되돌림 포함). .frm의 OCX
  속성은 파사드로 대입되고, BeginProperty Font는 StdFont로,
  .frx OleObjectBlob은 영속성 인터페이스 폴백 체인
  (IPersistStreamInit/Stream → IPersistStorage →
  IPersistFile → IPersistPropertyBag)으로 캡처/로드된다.
  어느 인터페이스가 거부해도 다음 인터페이스가 상태를 맡고,
  시도마다
  인터페이스/HRESULT/바이트 수/지문이 Output 로그에 남는다.
  라이브 OCX 호스트는 캔버스 재구성에도 보존돼, 캡처가
  실패해도 세션 안에서는 입력 상태가 옛 블롭으로 덮이지
  않는다. (2026-12-15: fpSpread 스트림 Save E_FAIL과
  MSACAL.Calendar 내부 편집 AccessViolation의 공통 원인은
  .NET `[ComImport]`가 관리 인터페이스 상속을 vtable에
  반영하지 않아 Save가 실제로는 빈 스트림 Load 슬롯을
  호출하던 것이었다. IPersistStream/StreamInit/Storage/
  File/PropertyBag와 IPicture 6개를 평탄화했고, ComImport에
  관리 베이스가 있으면 IdeCheck가 실패한다. 실제 Save
  경로는 Windows 재확인 대기다. 같은 날 F1Book 내부 편집
  진입에서 빈 MouseIcon(PICTYPE_NONE, 핸들 0)에 대한
  IPicture.SaveAsFile이 ExecutionEngineException으로
  fault해, SaveAsFile 전에 타입/핸들을 확인해 빈 그림은
  캡처를 건너뛰고, AccessViolation이 나면 그 호스트의
  그림 캡처를 영구 비활성화하게 했다. 그 뒤에도 같은
  예외가 `IPersistStreamInit.Save` 줄에서 재발해, 스트림
  Save를 AxHost와 같은 원시 포인터 경로로 바꿨다:
  RCW 캐스트·Interface 마샬링 없이 ole32
  `OleSaveToStream`이 GetClassID와 Save(clearDirty=TRUE)를
  구동하고, 앞에 기록되는 CLSID 16바이트는 일치할 때
  제거해 기존 블롭 형식을 유지한다. 양쪽 브랜치에
  푸시됐고(2026-12-15), Windows 재확인 대기다. 그
  `OleSaveToStream` 줄에서도 같은 예외가 재발해,
  컨트롤 Save 자체가 UI 활성화 상태에서 fault하는
  것으로 보고 캡처 시점을 옮겼다: 진입/속성 페이지·
  verb 스냅샷은 스칼라만(블롭 Save 없음, 활성화 전에
  촬영), 종료/닫힘 캡처는 UIDeactivate 후 저장된 .frx
  블롭과 diff해 기록한다. 라이브 호스트 보존이 세션 내
  입력 유지를 뒷받침한다. 후속(2026-12-15): 진입은 됐지만
  스크롤바만 움직이고 셀/시트 탭이 죽어 있었고 Esc 종료
  캡처에서도 같은 예외가 재발했다. ambient UserMode=False가
  셀 입력을 막는 것으로 보고 내부 편집 동안만
  UserMode=True로 뒤집고(활성화 전, -709 통지; design site의
  DesignMode 토글) 종료 캡처 후 False로 복원하며, 캡처는
  IPersistPropertyBag를 먼저 시도해 완전한 가방이 있으면
  스트림 Save를 호출하지 않는다(uncatchable fault 회피).
  후속 5(2026-12-15): 셀 편집은 됐지만 가방이 불완전해
  스트림 체인으로 폴백한 Esc 종료에서 같은 예외가
  재발해, 디자이너 종료/닫힘 캡처에서 인프로세스
  stream/storage/file Save를 완전히 제거했다. 캡처는
  property bag 전용이다: 불완전한 가방도 받아들이고
  (버려진 개체 값 이름은 Output 로그), 가방이 없거나
  전부 버려지면 블롭 캡처를 건너뛰어 저장된 블롭을
  건드리지 않으며 스칼라 동기화+라이브 호스트 보존이
  세션 내 입력을 지킨다. 대가: 스트림 블롭만 담는
  상태(가방이 버리는 셀 데이터 등)는 저장·재열람 후
  남지 않을 수 있다. Esc 종료마다 IDE가 죽는 것보다
  낫다는 판단이다. 후속(2026-12-15): AxHost.OcxState
  getter 캡처도 같은 예외로 fault해 제거했고, 가방
  개체 값은 그림->바이트/중첩 가방으로 변환해
  재열람·코드생성에서 재적용한다. Close Project는
  OCX 호스트를 Dispose하지 않고 분리해 빈 IDE로
  돌아간다. Windows 재확인 대기다.)
  (MuseVB 속성 가방 형식의 .frx 블롭은 타입 있는 대입으로 풀린다.
  Picture 등 불투명 블롭은 문서화된 제한으로 주석이 남는다).
  디자이너 캔버스도 모델이 있고 등록돼 있고 비트수가 맞으면
  실제 컨트롤을 그린다. Object Inspector에는 타입 라이브러리의
  속성(OLE_COLOR는 색상 행, IFontDisp는 폰트 행, 인덱스 속성은
  코드 전용)과 이벤트 서명이 뜨고, 더블클릭 스텁이 그 서명을
  쓴다. 도구상자 Custom 그룹에는 coclass마다 항목이 생긴다.
- **디자인 타임 vs 런타임 구분 (VS식, 명시적)**: 디자인
  화면에서 OCX를 클릭/드래그하면 **선택/이동**이다(디자이너가
  마우스와 커서를 소유: 이동 가능한 컨트롤 안쪽은 선택 여부와
  무관하게 항상 십자 이동 커서, 핸들/가장자리 밴드는 크기
  조절 커서 — 표준/.NET 커스텀/OCX, OCX 창 구조(자식 창/
  사이트에 붙은 창/windowless)와 무관하게 동일하다.
  2026-12-14 재확인: WM_SETCURSOR를 가로채지 않아 OCX가 자기
  커서로 되돌리거나, HWND 부모 관계만으로 소유자를 찾아
  사이트에 붙은 OCX 창을 놓치면 십자 커서도 드래그도
  OCX마다 달랐다. 이제 기하학적 히트 테스트로 컨트롤 영역
  전체를 디자이너가 소유한다). 표준/.NET 컨트롤 더블클릭은
  기본 이벤트 핸들러, 우클릭은 디자이너 메뉴다. 호스팅된
  OCX는 더블클릭 또는 우클릭 "내부 편집"으로 디자인 타임
  내부 편집 모드(VB6식)에 들어가 셀 선택·편집을 할 수 있고
  (주황 테두리+힌트 표시, OCX 기본 핸들러는 메뉴/인스펙터
  Events로), Esc 또는 바깥 클릭으로 나가면 스냅샷 diff
  동기화(undo 1단계)로 저장된다. 런타임(F5/만든 exe)에서는
  호스팅된 컨트롤이 직접 동작하지만, 컨트롤별 동작과 디자인
  타임 상태 복원은 Windows 검증이 남아 있다.
- **OCX 미설치 PC에서 만든 exe 실행 (2026-12-14)**: 등록되지
  않은 OCX 때문에 원시 JIT COMException(0x80040154) 대화상자로
  죽지 않는다. 활성화 실패를 잡아 컨트롤 이름/타입, CLSID,
  OCX 파일, 프로그램·OCX 비트수, 비트수에 맞는 regsvr32
  명령을 적은 한글 안내를 한 번(CLSID당) 보여주고, 컨트롤
  자리에는 이름이 적힌 자리표시자를 그리며, 속성/메서드
  접근은 기본값/무동작으로 처리해 프로그램은 계속 실행된다.
  상세 진단은 로그(Diagnostics/Trace)에 남는다.
- **비트수 결정 (명시적)**: 대부분의 레거시 OCX는 32비트이고
  64비트 프로세스는 32비트 OCX를 인프로세스로 호스팅할 수 없다.
  32비트 OCX를 쓰는 프로젝트의 만든 exe는 **win-x86**을
  타깃한다(framework apphost 템플릿 win-x86, publish는
  `-r win-x86`, deps.json도 win-x86; 대상 PC에는 32비트
  .NET 10 Desktop Runtime 필요). 64비트 OCX만 쓰면 win-x64,
  32+64 혼합은 명확한 컴파일 오류다. 비트수를 알 수 없으면
  32비트로 가정하고 그 사실을 빌드 출력에 적는다. 디자이너는
  IDE 프로세스 비트수가 OCX와 맞을 때만 실제 컨트롤을 그리고,
  아니면 이유와 안내 배너가 있는 플레이스홀더를 그린다.
  **32비트 OCX 사용법 (대부분의 OCX가 32비트다)**: 릴리스
  패키지는 `win-x64/`와 `win-x86/` IDE를 둘 다 담는다. 32비트
  OCX 프로젝트를 x64 IDE에서 열면 같은 프로젝트를 **win-x86
  IDE로 다시 열지** 한 번 물어보고(Project 메뉴에서도 수동
  실행 가능), 소스 트리에서는 x86 IDE를 먼저 publish한 뒤
  다시 연다. publish는 진행 대화상자로 로그를 실시간 표시하고
  (취소 가능), `-p:UseAppHost=false`라 RID별 apphost 팩을
  NuGet에서 받지 않는다. 결과는
  `%LOCALAPPDATA%\MuseVB\ide-cache\win-x86`에 캐시되어 다음부터
  재사용되며, 32비트 dotnet 호스트
  (`C:\Program Files (x86)\dotnet\dotnet.exe`, 즉 32비트
  .NET 10 Desktop Runtime)로 실행된다. 런타임이 없으면 publish
  전에 설치 안내를 띄우고, publish가 실패하면 dotnet 오류
  꼬리를 대화상자에 그대로 보여준다. 만든 exe는 win-x86이고, 대상 PC에는 32비트
  .NET 10 Desktop Runtime + OCX 등록(regsvr32, 32비트 OCX는
  SysWOW64의 regsvr32)이 필요하다. 64비트 커스텀 .NET 컨트롤은
  64비트 IDE에서 그대로 동작한다. framework Make에
  win-x86 apphost 팩이 없으면 `dotnet publish -r win-x86`을 한 번
  돌려 NuGet 캐시에 받으라는 명확한 오류가 난다
  (`MuseVB_APPHOST_X86`로 템플릿 직접 지정도 가능).
- **폴백**: 타입 라이브러리 모델이 없으면(참조/파일 없음,
  Windows가 아닌 곳에서 빌드) OCX 컨트롤은 이름+이유가 적힌
  플레이스홀더로 렌더링/컴파일되고 빌드 경고가 남는다(조용히
  넘어가지 않는다). 단, OCX 전용 멤버를 쓰는 코드는 모델이
  있어야 컴파일된다(플레이스홀더는 공통 표면만 있다). 실행
  시점에 OCX가 등록돼 있지 않거나 비트수가 다르면 CLSID와
  해결법(regsvr32, win-x86)을 적은 명확한 오류로 멈춘다.
  배포 시 OCX 등록은 대상 PC에서 해야 한다(VB6과 동일;
  regsvr32, 32비트 OCX는 SysWOW64의 regsvr32).
- 헤드리스 증명 범위: 모델→래퍼 생성/컴파일, 코드 생성 연결,
  .frx 가방 왕복, PE 비트수, RID 결정, 인스펙터 행은 픽스처로
  Linux에서 테스트된다. 타입 라이브러리 리더와 실제 OCX
  호스팅(AxHost 활성화, 이벤트 싱크, OleObjectBlob 로드)은
  Windows + 실제 등록 OCX에서만 확인할 수 있다
  (`WINDOWS-CHECKLIST.md`의 ActiveX 항목).
- **참조 컨트롤 전체 기능 노출 (목표, 2026-12-13)**:
  레퍼런스로 불러온 컨트롤의 원래 기능을 쓸 수 있도록 래퍼를
  생성한다. 실제 컨트롤별 동작은 Windows 검증이 필요하다.
  OCX는 타입 라이브러리의 **모든** 속성(인덱스, 열거형 이름
  값, hidden 포함)/메서드(선택 파라미터의 IsMissing 의미,
  ByRef, 배열, Variant, 객체 반환)/이벤트(전 파라미터 타입,
  ByRef Cancel, 상속·복수 source 인터페이스)가 래퍼로
  생성되고, 열거형/상수는 코드에서 이름으로 쓴다
  (`ScrollBarsBoth`, `SpreadLib.ScrollBarsVertical`).
  비컨트롤 coclass도 `Dim x As New Lib.Class`로 만든다.
  모델에 없는 멤버는 늦은 바인딩(`SetMember`/`CallMember`)으로
  동작하고, .frm의 미지 속성도 주석이 아니라 늦은 바인딩
  대입으로 적용된다. 디자이너에서는 OCX 자체 속성 페이지
  (우클릭 Properties..., ISpecifyPropertyPages), ambient
  UserMode=False, 전 속성 인스펙터 행(열거형 콤보, hidden/
  인덱스/읽기 전용은 이유와 함께 표시)을 지원하고, 디자인
  타임 값은 .frx 가방에 전 Variant 타입으로 저장된다.
  속성 페이지/동사(DoVerb)를 열기 전에 라이브 값을
  스냅샷으로 뜨고, 닫으면 IDispatch로 되읽어 **다이얼로그에서
  실제로 바뀐 값만** 모델과 동기화한다(2026-12-14; 모델과
  비교하던 첫 구현은 fpSpread 기본값·휘발성 런타임 상태
  약 300개를 .frm에 쓰고 재적용 때 ActiveCol에서 활성화가
  실패해 플레이스홀더로 떨어졌다): 스칼라/열거형/OLE 색상은
  .frm 텍스트 줄, Font는 BeginProperty 블록, Picture/배열은
  .frx 블롭, 복잡한 상태는 OleObjectBlob(IPersistStream,
  없으면 IPersistPropertyBag를 MuseVB 가방 블롭으로)으로
  저장되어 저장·재열기·Make를 거쳐 유지된다. 동기화는
  하나의 실행 취소 단계이고 문서를 dirty로 만들며
  인스펙터가 새 값을 보여준다. 인덱스/읽기 전용/쓰기 전용/
  hidden/restricted/non-browsable/extender/휘발성(ActiveCol,
  hWnd, Action 등) 속성은 읽지도 저장하지도 않고, 저장된
  휘발성 값은 재적용도 하지 않는다(이미 오염된 .frm도 실제
  컨트롤로 열린다). 속성별 읽기 실패와 OleObjectBlob 캡처
  실패는 진단으로만 격리된다(나머지는 동기화, 컨트롤은
  호스팅 유지, 플레이스홀더 교체 없음). 타입 라이브러리가
  getter를 선언했지만 디자인 타임에 0x80020009(쓰기 전용)로
  거부하는 셀-컨텍스트 속성(vaSpread의 BlockMode/CellType/
  Type*/Print* 등 약 130개)은 관찰 즉시 컨트롤별로 기억해
  다시 읽지 않으며, 로그는 속성별이 아니라 요약 한 줄만
  남는다(2026-12-14). 그런 속성의 상태는 OleObjectBlob/
  속성 가방으로만 유지되므로, 컨트롤이 스트림·가방 저장
  둘 다 거부하면 그 속성을 디자이너
  내부에서 바꾼 값은 저장되지 않는다 — 코드에서 설정하는
  것은 런타임에 정상 동작한다. 디자인 타임 내부 작업은
  우클릭 동사(-7 자체 디자이너)/속성 페이지 또는 내부 편집
  모드(더블클릭)로 하고, 종료 시 동기화된다.
  .NET 커스텀 컨트롤은 상속 포함 전체 표면(속성/이벤트 전체
  시그니처/메서드/필드, 실제 열거형 값, Browsable/Category/
  DefaultValue/TypeConverter/UITypeEditor 메타데이터)이
  카탈로그·인스펙터·직렬화에 반영되고, 복합 타입 값은
  TypeConverter 문자열로 무손실 저장·복원되며, 선언된
  UITypeEditor는 디자이너에서 실제로 실행된다. 남은 진짜
  제한은 플랫폼 제한뿐이다: 비트수(위), open generic
  컨트롤은 타입 인자 없이 배치 불가, OCX 레코드(UDT)
  VT_RECORD 마샬링 미지원, 명시적 인터페이스 구현 멤버는
  인터페이스 캐스트로만 호출. 라이선스 컨트롤은 개발자
  라이선스 키(HKCR\Licenses\<CLSID>)를 읽어 생성 때
  전달한다(2026-12-13, Farpoint Spread 활성화 실패 수정 —
  활성화 실패 시 서버/프로세스 비트수 양쪽, 등록 서버 경로,
  실제 HRESULT를 메시지에 적는다).
- 어셈블리 탐색은 메타데이터만 읽는다 (로드/실행 없음). 그래서
  네이티브 dll/ocx를 .NET 탭에서 고르면 명확한 오류가 나고,
  깨진 dll을 둘러보는 것만으로 코드가 실행되지 않는다.

## 프로그램/폼 아이콘 (2026-12-13)

리소스 편집기는 다음으로 미루고, 아이콘부터 지원한다. 만든
exe와 폼 창에 아이콘이 항상 표시되고, 설정이 없어도 빈/
일반 아이콘이 되지 않는다.

- **프로그램 아이콘**: 프로젝트 속성 대화상자의 Icon 행에서
  .ico를 고른다 (미리보기 + Browse…/Clear). 고른 파일은
  프로젝트 폴더로 복사되고 `.vbp`에 `MuseVBIcon=app.ico` 확장
  키로 상대 경로만 저장된다. 키가 없으면 .vbp는 순수 VB6
  형식 그대로다. 같은 이름의 다른 파일이 이미 있으면
  덮어쓸지 묻고, 아이콘이 아닌 파일은 복사 전에 거부된다.
- **폼 아이콘**: Object Inspector의 Icon 행(Appearance).
  더블클릭하면 .ico 선택 대화상자가 열리고 파일이 .frm 옆
  폴더로 복사된다. `.frm`에는 루트 블록에
  `MuseVBIcon = "app.ico"` 확장 속성 줄로 저장돼 다른 디자이너
  속성과 같은 방식으로 바이트 안정 왕복한다. 비우면 줄이
  사라지고 프로그램 아이콘을 쓴다. 디자이너 캔버스 제목줄에
  16×16 미리보기가 뜨고, 파일이 없거나 깨졌으면 `?`
  플레이스홀더 + Inspector에 `(not found)`/`(invalid .ico)`
  표시가 뜬다 (죽지 않는다).
- **우선순위** (VB6의 IconForm 동작): exe 아이콘은 프로젝트
  아이콘 → 시작 폼 아이콘 → MuseVB 기본 아이콘 순이다. 폼 창
  아이콘은 폼 아이콘 → 프로젝트 아이콘 → exe 아이콘 순이다.
- **exe 임베딩**: 모든 배포 형태(framework/single-file/
  self-contained 계열)의 exe에 PE 아이콘 리소스
  (RT_ICON/RT_GROUP_ICON)를 직접 스탬프한다
  (`PeVersionResource.cs` 확장). 버전 리소스와 manifest,
  single-file 번들 오버레이는 보존되고, 기존 리소스 데이터는
  복제하지 않는다 (self-contained-compressed 실측 증가
  37,750 bytes). 멀티 사이즈 .ico(16/32/48/256 PNG 항목,
  BMP/DIB 항목 포함)를 그대로 넣는다.
- **폼 런타임**: 아이콘 바이트는 어셈블리 매니페스트
  리소스(`MuseVB.ProjectIcon.ico`, `MuseVB.FormIcon.<폼이름>.ico`)
  로 임베딩되고 생성 코드가 `Form.Icon`을 설정한다.
  publish 배포 형태에서도 임시 SDK 프로젝트에 같은
  리소스를 넣어 다시 임베딩한다.
- **기본 아이콘**: MuseVB 기본 아이콘(파란 둥근 사각형에 흰색
  mVB 모노그램 — muse + VB, 옛 V7 표식에서 교체,
  16/24/32/48/64/128/256, 15,937 bytes)을 동봉한다.
  MuseVB.IDE와 MuseVB.Designer 자체 exe/창도 이 아이콘을 쓴다.
- **오류 처리**: 프로젝트/폼 아이콘 파일이 없거나 .ico가
  아니면 빌드가 명확한 오류로 멈춘다 (조용히 다른 아이콘으로
  만들지 않는다). VB6 레거시 `Icon = "Form1.frx":0000`은
  보존만 하고 읽지 않으며(Inspector에 `(.frx, not loaded)`
  표시), MuseVB 아이콘을 설정하면 그 줄이 교체된다.

## 알려진 제한

- Windows 실행 검증이 남아 있다 (샘플 exe 창 표시, 타이머 틱, 메뉴,
  디자이너/IDE GUI 상호작용·DPI·Build/Make/Run, 편집기 강조·스크롤).
  Linux에서는 컴파일/생성 코드/크기/헤드리스 코어까지만 확인했다.
- Git 연동은 v1이다: 충돌 해결 UI, 히스토리 그래프, 브랜치
  전환 UI가 없다. Pull은 fast-forward만 하고, 충돌은 git 출력이
  Output 패널에 그대로 뜬다.
- IDE 편집기는 v1이다: 코드 접기/완성/미니맵/전체 파일 찾기 없음,
  현재 줄 표시는 거터만, 자동 들여쓰기는 기본 수준. 오류 목록에서
  `.frm` 디자이너 구간 오류와 생성 `.cs` 오류는 점프할 문서가 없다.
- `.frx` 바이너리: OCX OleObjectBlob은 실제 컨트롤에 로드되고
  MuseVB 속성 가방 블롭은 타입 있는 대입으로 풀리지만, Picture/Icon/
  List 같은 불투명 블롭은 읽지 않는다(생성 코드 주석, 런타임
  `LoadPicture`는 동작). 아이콘은 MuseVBIcon(.ico 파일) 방식으로
  지원한다 (위 참조). VB6 .frx 블롭 형식은 컨트롤별 비공개
  형식이라 MuseVB 가방 형식이 VB6과 바이트 호환이라고 주장하지
  않는다.
- DataGrid/DataGridView는 기본만: 배열·ADO Recordset
  DataSource 스냅샷 바인딩(디자인 타임 DataSource 포함),
  Row/Col/Text, AddItem/RemoveItem/Clear. 그리드 편집의
  Recordset 반영과 Columns 컬렉션은 없음.
- Shape 둥근 모서리/해치 FillStyle, Line DrawMode, ListBox
  Style=1(체크박스 목록), Frame BorderStyle=0은 근사/미매핑이다.
- `ScaleMode`가 twips가 아닌 폼은 twips로 생성된다 (주석 표시).
- 시작 폼을 닫으면 앱이 끝난다 (VB6는 다른 폼이 열려 있으면 계속
  실행). 기본 인스턴스 참조 시 `Form_Load`는 첫 Show 때 실행된다
  (VB6는 로드 시점).
- 컨트롤 배열 인덱스가 듬성듬성하면 빈 슬롯도 만들어진다
  (`Count`는 최대 인덱스+1).
- `Format` 부분집합, `Len` 저장 크기 의미, `CLng` Int32 범위,
  배열 2차원까지, UDT 필드 스칼라만, 이름 있는 인자 미지원.
- `Class_Terminate` 자동 호출 없음. `Dim As New` 즉시 생성.
- OCX 실제 호스팅은 Windows 검증이 남아 있다(타입 라이브러리
  리더, AxHost 활성화/이벤트, win-x86 exe 실행). 특히 디자인
  타임 상태 저장은 미확인이다: 2026-12-17에 고친
  IPersistPropertyBag IID와 VARIANT 마샬링 수정이 실제
  F1Book/fpSpread 프로젝트(캘린더 예제)를 저장된 모습 그대로
  여는지, 내부 편집 후 저장·재열기에서 유지되는지 Windows
  재테스트가 필요하다. 모델이 없는 빌드에서는 플레이스홀더
  폴백이다 (위 참조).
- 설치 마법사(GUI 4단계 + 하드닝)의 실제 설치·OCX 등록·제거
  흐름도 Windows 확인이 남아 있다.
- 범위 밖 문장/컨트롤은 조용히 틀리게 생성하지 않고 컴파일 오류를 낸다.
