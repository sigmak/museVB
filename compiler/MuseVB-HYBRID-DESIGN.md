# MuseVB 하이브리드 언어 설계 — VB6와 .NET의 중간 지점

작성일: 2026-12-14
상태: H1(타입·Imports) 구현 완료 2026-12-14 (적합성 279/279,
기존 264케이스 무변경 통과, 샘플 `samples/13-Hybrid`).
H2 이후는 설계 단계. 사용자 승인으로 작성한다.
전제 문서: `MuseVB-COMPILER-DESIGN.md`(컴파일러 방식), `MuseVB-ROADMAP.md`
(로드맵 1~5단계 완료), `README.md`(현재 상태).

---

## 0. 최상위 원칙 — 양쪽 호환, 무변경 마이그레이션

이 설계의 모든 결정은 아래 원칙 아래에 있다. 다른 절과 충돌하면
이 절이 이긴다.

1. **기존 VB6 소스는 수정 없이 컴파일된다.** 지금 컴파일되는
   프로젝트(.vbp/.frm/.bas/.cls)는 하이브리드 확장 이후에도
   **한 글자도 고치지 않고** 같은 의미로 컴파일·동작한다.
   이것이 마이그레이션 보장이다.
2. **.NET 문법은 추가형 opt-in이다.** 새 문법은 파일 단위
   (`Imports`)나 프로시저 단위(`Try...Catch`)로 켜는 것이며,
   쓰지 않는 파일·프로시저의 의미는 바뀌지 않는다.
3. **VB6 의미는 깨지 않는다.** Variant(Empty/Null 전파, 오류 94),
   `On Error`/`Err`/`Resume`, 기본 속성, `ByRef` 기본값,
   VB6 배열 의미(`Option Base`, `ReDim Preserve`, 경계 오류),
   암묵 변환·반올림, 대소문자 무시 식별자, 줄 연속(`_`)과
   암묵 줄 종료는 그대로다. .NET식 엄격함을 기존 코드에
   소급 적용하지 않는다.
4. **새 키워드는 문맥 키워드다.** `Try`, `Catch`, `Using`,
   `Imports`, `Of`, `Async`, `Await` 등은 VB6 식별자로 쓰인
   기존 코드에서 계속 식별자로 동작해야 한다. 문법 확장이
   기존 식별자를 예약어로 빼앗아 컴파일을 깨는 일은 없다.
5. **범위 밖은 오류로 낸다.** 로드맵의 기존 규칙 그대로,
   지원하지 않는 .NET 문법은 조용히 틀리게 생성하지 않고
   위치와 이유를 적은 컴파일 오류를 낸다.

즉 MuseVB은 "VB6를 .NET 문법으로 다시 쓰는 도구"가 아니다.
**VB6 프로젝트가 그대로 살아 있고, 필요한 자리에서만 .NET을
꺼내 쓰는 하나의 언어**다.

---

## 1. 목표 / 비목표

### 1.1 목표

- VB6 문법과 .NET(VB.NET/C#) 문법을 **하나의 언어에서 연결**한다.
  두 문법을 따로 두는 게 아니라, 타입 체계·오류 처리·이벤트가
  서로 맞물린다.
- `Dim list As New List(Of String)`처럼 .NET 타입을 VB6 코드에서
  바로 선언·사용한다. 문자열 이름으로 부르는 `DotNet.Call/New`는
  하위 호환으로 유지하되, 새 코드는 직접 문법을 쓴다.
- `Imports System.IO`로 네임스페이스를 짧게 쓴다.
- `Try...Catch...Finally`와 `On Error`가 **프로시저 단위로 공존**한다.
- .NET 이벤트를 VB6식 `<이름>_<이벤트>` 핸들러로 받는다
  (이미 컨트롤에서 하는 방식의 일반화).
- 쉽고 가볍고 빠르다는 기존 기준 유지: 생성 C#는 사람이 읽을 수
  있고, exe 크기와 빌드 속도를 해치지 않는다.

### 1.2 비목표

- **VB.NET 전체 호환이 아니다.** VB.NET 프로젝트를 그대로
  가져오는 것은 목표가 아니다. LINQ 쿼리 문법, XML 리터럴,
  `Option Strict On`식 전면 엄격 모드는 범위 밖이다(§7).
- **C# 문법 수용이 아니다.** 중괄호, 세미콜론, `var` 같은
  C# 표기는 받지 않는다. MuseVB의 표기는 VB 계열로 통일한다.
- **VB6 의미의 현대화가 아니다.** Variant를 없애거나, 기본
  속성을 금지하거나, 배열을 0-기반으로 강제하지 않는다.
- **새 런타임이 아니다.** 여전히 VB6→C# 생성 + Roslyn +
  작은 `MuseVB.Runtime` 구조다. 하이브리드는 문법·의미 층의
  확장이다.

---

## 2. 현재 상태 (출발점)

지금 MuseVB에서 .NET을 쓰는 길은 세 가지다.

| 길 | 형태 | 한계 |
|---|---|---|
| `DotNet.Call/New/Invoke/CallGeneric` | 문자열 리터럴 타입·멤버를 컴파일 시점에 직접 C# 호출로 낮춤 | 타입을 문자열로 써야 하고, 선언 타입으로 못 쓴다 |
| 참조한 .NET 컨트롤/타입 | 도구상자 컨트롤, `TreeView1.Nodes.Add "root"` 같은 직접 멤버 호출 | 컨트롤 중심, 일반 .NET 타입 선언은 안 된다 |
| 내장 shim | ADO(`ADODB.Connection`), CommonDialog | 특정 라이브러리 전용 |

즉 "VB6 코드 안에서 .NET **호출**"은 되지만, ".NET **타입을
선언**하고 .NET 문법으로 쓰는 것"은 안 된다. 하이브리드 확장은
이 간격을 메운다. 기존 세 길은 전부 그대로 유지된다(§0-1).

---

## 3. 타입 통합

### 3.1 하나의 타입 체계

VB6 타입과 .NET 타입은 별도 세계가 아니라 하나의 표다.
생성 C#에서는 이미 이렇게 대응하고 있으며, 하이브리드는 이
대응을 **소스 문법으로 노출**하는 것이다.

| MuseVB 표기 | 생성 C# | 비고 |
|---|---|---|
| `Boolean` | `bool` | |
| `Byte` | `byte` | |
| `Integer` | `short` | 16비트, 오버플로 검사 (VB6 의미 유지) |
| `Long` | `int` | 32비트 (VB6 의미 유지) |
| `LongLong` (신규, opt-in) | `long` | VB6에 없던 64비트. 기존 `Long`의 의미를 바꾸지 않기 위해 별도 이름 |
| `Single` / `Double` | `float` / `double` | |
| `Currency` | `decimal` 기반 | 기존과 동일 |
| `Decimal` (신규 표기) | `decimal` | .NET식 이름 허용 |
| `String` | `string` | 기본값 `""` (VB6 의미). `Nothing` 대입은 §6 |
| `Date` | `DateTime` | 0 = 1899-12-30 |
| `Variant` | `VbVariant` | Empty/Null/서브타입 의미 유지 |
| `Object` | `object` | 늦은 바인딩 대상 |
| `List(Of String)` 등 | `List<string>` | §3.3 |
| `System.IO.FileStream` 등 | 그대로 | `Imports`로 단축 가능 |
| 클래스 모듈 / UDT / Enum | `class` / `struct` / `enum` | 기존과 동일 |

원칙: **기존 이름의 의미는 절대 바뀌지 않는다.** .NET과 이름이
겹치는 경우(`Long` 등)는 VB6 의미가 이기고, .NET 의미는 새
이름(`LongLong`)이나 전체 이름(`System.Int64`)으로 쓴다.

### 3.2 Variant가 .NET 객체를 담는다

- `Dim v As Variant`에 .NET 객체를 `Set v = New List(Of String)`
  으로 담을 수 있다. `VarType`은 `vbObject`를 돌려준다.
- Variant에 담긴 .NET 객체의 멤버 호출은 늦은 바인딩으로
  생성한다(기존 `Object` 늦은 바인딩 경로 재사용). 멤버가
  없으면 VB6 오류 438.
- 반대로 .NET 타입 변수에 Variant를 대입하면 기존 VB6 변환
  규칙으로 풀어서 넣는다. Null이면 오류 94, Empty면 기본값.
- `TypeOf v Is List(Of String)`이 동작한다.

이것이 "연결"의 핵심이다. VB6 습관(Variant에 아무거나 담기)과
.NET 객체가 한 변수 체계 안에서 만난다.

### 3.3 제네릭 타입 문법

```vb
Imports System.Collections.Generic

Dim names As New List(Of String)
names.Add "철수"
Dim map As New Dictionary(Of String, Long)
Dim pair As KeyValuePair(Of String, Long)
```

- `타입(Of 타입인자, ...)` 표기(VB.NET식). 중첩 가능:
  `List(Of List(Of String))`.
- 선언, 파라미터, 반환 타입, `New`, `TypeOf ... Is`, 캐스트
  (`CType(x, List(Of String))` 신규 허용)에서 쓴다.
- 타입 인자는 VB6 타입 이름도 받는다: `List(Of Long)`은
  `List<int>`이다(§3.1 표 적용). 이게 타입 통합의 증거다.
- 제네릭 **메서드** 호출의 타입 인자 추론은 생성 C#에 맡긴다.
  명시 표기 `obj.Method(Of String)(...)`는 후순위(§9 단계 3).
- 제네릭 타입 **선언**(사용자 클래스에 `Class Box(Of T)`)은
  후순위다. 먼저 쓰는 쪽부터 연다.

### 3.4 배열

- VB6 배열(`Dim a(10) As Long`, `ReDim Preserve`, `Option Base`)은
  의미 그대로다.
- .NET 배열은 `Long()` 표기를 허용한다:
  `Dim a As Long() = New Long() {1, 2, 3}` — 단, 이는 opt-in
  표기이며 기존 `Dim a() As Long`(동적 배열 선언)과 충돌하지
  않게 파서가 구분한다. 구분이 모호하면 기존 해석이 이긴다(§0-4).
- `List(Of T)` ↔ VB6 배열 변환은 명시 메서드로만 한다.
  암묵 변환으로 의미를 흐리지 않는다.

---

## 4. Imports와 이름 풀이

```vb
Imports System.IO
Imports System.Collections.Generic
Imports IO = System.IO          ' 별칭 (후순위)

Dim text As String = File.ReadAllText("a.txt")
```

- `Imports`는 파일 맨 위(모듈/클래스/폼 코드 구간)에만 쓴다.
  파일 단위 opt-in이며, 없는 파일은 기존 이름 풀이 그대로다.
- 이름 풀이 순서: ① 지역/모듈 심볼 ② 프로젝트 타입(폼/모듈/
  클래스/Enum) ③ 내장 함수·상수 ④ `Imports`한 네임스페이스의
  타입 ⑤ 전체 이름. **기존 심볼이 항상 .NET 타입보다 먼저다.**
  예를 들어 프로젝트에 `File`이라는 모듈이 있으면 `File`은
  그 모듈이고, .NET 파일은 `System.IO.File`로 쓴다. 기존 코드가
  `Imports` 추가만으로 의미가 바뀌는 일은 없다.
- 프로젝트 단위 기본 Imports는 두지 않는다. 파일마다 명시하는
  것이 무변경 보장에 안전하다. (IDE 새 파일 템플릿에는
  자주 쓰는 Imports를 넣어 줄 수 있다 — 템플릿은 신규 코드다.)
- 허용 목록: 기존 `DotNet` 허용 목록(`System.*` + 명시 참조한
  어셈블리)을 그대로 적용한다. 참조하지 않은 어셈블리의 타입은
  컴파일 오류로 이유를 적는다.

---

## 5. 오류 처리 공존 — On Error와 Try/Catch

### 5.1 규칙

- **프로시저 단위로 한쪽만 쓴다.** 한 프로시저 안에 `On Error`와
  `Try`를 섞지 않는다. 섞으면 컴파일 오류로 위치를 적는다.
  이유: `Resume`의 재개 의미와 구조적 예외는 한 프로시저 안에서
  합칠 수 없고, 합치는 척하면 의미가 조용히 깨진다.
- 프로젝트 안에서는 프로시저마다 다르게 골라도 된다. 옛 코드는
  `On Error` 그대로, 새 코드는 `Try...Catch`.
- 두 방식은 **같은 오류를 본다.** `Try`에서 잡은 .NET 예외는
  `Err.Number`/`Err.Description`에도 채워지고, `On Error`로
  잡은 오류는 `Catch ex As Exception`으로도 잡힌다. 변환표는
  기존 Err 매핑(VB6 번호 유지)을 재사용한다.

### 5.2 문법

```vb
Sub LoadFile()
    Try
        Dim text As String = File.ReadAllText("a.txt")
        MsgBox text
    Catch ex As FileNotFoundException
        MsgBox "파일 없음: " & ex.FileName
    Catch ex As Exception When Err.Number = 53
        MsgBox "VB6 오류 53"
    Finally
        ' 정리
    End Try
End Sub
```

- `Catch` 타입 생략, `When` 필터, `Finally`, `Throw`(신규),
  `Throw ex` 재던지기 지원.
- `Exit Try`는 두지 않는다(VB.NET에도 없다). `Return`/`Exit Sub`로
  빠져나가면 `Finally`는 실행된다.
- `Try` 안의 `GoTo`로 블록 밖 레이블로 나가는 것은 금지한다
  (컴파일 오류). 레이블 점프가 필요한 코드는 `On Error` 방식을
  쓰면 된다 — 기존 코드가 이미 그렇다.

### 5.3 생성 방식

기존 `On Error` 상태 머신 생성은 건드리지 않는다. `Try`는
생성 C#의 `try/catch/finally`로 직접 낮추고, 경계에서
`Err` 상태를 동기화하는 얇은 코드를 넣는다.

---

## 6. Nothing / Null / Empty

세 가지 "없음"이 공존하므로 규칙을 고정한다.

| 값 | 뜻 | 어디서 |
|---|---|---|
| `Empty` | 초기화 안 된 Variant | VB6 의미 그대로 |
| `Null` | 데이터 없음 (DB 등) | Variant 전용, 전파·오류 94 그대로 |
| `Nothing` | 객체 참조 없음 | VB6 객체 변수 + .NET 참조 타입 |

- .NET 참조 타입 변수(`Dim list As List(Of String)`)의 기본값은
  `Nothing`이다. `If list Is Nothing Then`으로 검사한다.
- `String` 변수는 기존대로 기본값 `""`다. `s = Nothing` 대입은
  VB6처럼 `""`가 된다(기존 의미 유지). .NET 메서드에 `Nothing`을
  직접 넘기면 C# `null`로 생성한다 — 인자 자리에서는 문맥이
  분명하기 때문이다.
- Null 허용 값 타입 표기 `Long?`는 후순위(§9 단계 3).
  그전까지는 Variant가 그 역할을 한다.
- nullable 참조 타입 경고(C#식 `string?` 분석)는 도입하지 않는다.
  VB6 코드에 경고를 소급하지 않기 위해서다.

---

## 7. 그 밖의 문법 범위

| 기능 | 범위 | 비고 |
|---|---|---|
| `Using ... End Using` | 도입 | `IDisposable` 정리. `Using cn = New ...` 형태 |
| `For Each` | 이미 있음 | .NET 컬렉션(`List(Of T)`) 순회로 확장 |
| 문자열 보간 `$"합계={total}"` | 도입 | 생성 C# 보간으로 낮춤. 기존 문자열 의미 무변경 |
| 람다 `Function(x) x * 2` | 제한 도입 | .NET 델리게이트 인자 자리에서만. 변수에 담는 람다는 후순위 |
| `Async`/`Await` | 후순위, 별도 결정 | §8 |
| LINQ 쿼리 문법 (`From x In ...`) | 비목표 | 메서드 체인(`list.Where(...)` + 람다)으로 충분 |
| `Option Strict` | 비목표 | 기존 코드 소급 금지 원칙과 충돌 |
| 연산자 오버로딩 선언 | 비목표 | .NET 타입의 연산자는 사용만 가능 |
| 확장 메서드 선언 | 비목표 | 사용은 가능(Imports한 네임스페이스) |
| `Namespace ... End Namespace` 선언 | 후순위 | 프로젝트 타입은 지금처럼 전역. 선언 도입 시 기존 이름 풀이 유지가 조건 |
| 속성(Attribute) 선언/사용 | 후순위 | 기존 `Attribute` 줄 무시 동작 유지가 조건 |

기준은 하나다: **VB6 개발자가 .NET을 쓰려고 실제로 필요한가,
그리고 기존 의미를 깨지 않는가.**

---

## 8. Async/Await — 후순위, 별도 결정

- WinForms 이벤트 핸들러에서 `Async Sub` + `Await`는 실용 가치가
  크다(HTTP, 파일 입출력). 그러나 `On Error` 프로시저와의 상호작용,
  폼 수명, 동기화 컨텍스트 등 설계 결정이 여럿이라 하이브리드
  1차 범위에서 뺀다.
- 도입한다면 규칙은: `Async`는 프로시저 단위 opt-in, `On Error`와
  같은 프로시저에 섞지 않음(§5.1과 같은 규칙), 반환은
  `Task`/`Task(Of T)`를 MuseVB 타입으로 노출.
- 결정 지점: 단계 2 완료 후 사용자가 정한다.

---

## 9. .NET 이벤트 → VB6 핸들러

이미 컨트롤에서 쓰는 규칙을 일반 객체로 넓힌다.

```vb
Private WithEvents watcher As FileSystemWatcher

Sub Form_Load()
    Set watcher = New FileSystemWatcher("C:\data")
    watcher.EnableRaisingEvents = True
End Sub

Sub watcher_Changed(sender As Object, e As FileSystemEventArgs)
    Debug.Print e.FullPath
End Sub
```

- `WithEvents` 변수에 .NET 타입을 선언할 수 있다. 핸들러 이름은
  `<변수>_<이벤트>` 규칙 그대로다.
- 핸들러 서명은 .NET 이벤트 서명을 그대로 받는다
  (`sender`, `e`). 인자를 생략한 VB6식 핸들러
  (`Sub watcher_Changed()`)도 허용한다 — 기존 컨트롤 핸들러와
  같은 관용이다.
- `AddHandler`/`RemoveHandler` 문법도 도입한다(동적 연결용).
  생성 C#의 `+=`/`-=`로 낮춘다.
- 기존 클래스 모듈 `Event`/`RaiseEvent`/`WithEvents` 의미는
  그대로다. .NET 이벤트와 같은 이름 규칙을 공유할 뿐이다.

---

## 10. 문법 확장 계획 (ANTLR)

현재 파서는 체크인된 생성 파일(`src/MuseVB.Compiler.Core/Grammar/`
의 `VB6Lexer.cs`/`VB6Parser.cs` 등 6개)이며, 문법 원본은
인터프리터 포크의 `VB6.g4`다. 하이브리드 확장은 이 구조를
전제로 계획한다.

1. **문법 원본을 compiler 쪽으로 가져온다.** `VB6.g4`를
   `compiler/src/MuseVB.Compiler.Core/Grammar/VB6.g4`로 복사해
   확장 지점을 표시한다. 인터프리터 포크는 건드리지 않는다
   (기준 구현 유지). 재생성은 Linux에서 ANTLR로 하고 생성
   파일 6개를 체크인하는 기존 방식 그대로다 — Windows 빌드에
   Java가 필요해지지 않는다.
2. **문맥 키워드 전략.** 새 키워드는 렉서 토큰으로 추가하지
   않고, 파서 규칙에서 식별자 텍스트로 판정한다(또는 ANTLR의
   문맥 판정을 쓴다). `Dim Try As Long` 같은 기존 코드가
   계속 컴파일되는지 적합성 케이스로 고정한다(§0-4).
3. **확장은 가산적(additive)으로만.** 기존 규칙의 대안을
   지우거나 의미를 바꾸지 않고, 새 대안만 추가한다. 파싱
   모호성이 생기면 기존 해석이 이기도록 우선순위를 정한다.
4. **AST는 기존 `Ast.cs` 확장.** 새 노드(`TryStmt`, `UsingStmt`,
   `GenericTypeRef`, `ImportsDecl` 등)를 추가하고, 기존 노드는
   바꾸지 않는다. 의미 분석·코드 생성(`CodeGen.cs`)도 같은
   방식으로 가산한다.
5. **IDE 토크나이저 동기화.** `MuseVB.IDE.Core`의 토크나이저와
   프로시저 스캐너가 새 문법(`Try`, `Imports` 등)을 키워드로
   강조하고 스캔에서 깨지지 않게 함께 갱신한다. 단, 식별자로
   쓰인 `Try`를 키워드로 칠하는 정도의 오차는 허용한다
   (편집기 표시 문제이지 컴파일 문제가 아니다).

위험: ANTLR 문법 확장에서 가장 큰 위험은 기존 문장의 파싱이
달라지는 것이다. 그래서 §12의 무변경 검증이 단계마다 필수다.

---

## 11. 코드 생성 낮춤 (C#)

- 새 문법은 전부 **직접 C#으로 낮춘다.** 리플렉션 경유 없음.
  `List(Of String)` → `List<string>`, `Try` → `try/catch`,
  `Using` → `using`, 보간 → 보간, 람다 → 람다.
- 타입 이름 풀이는 기존 `ResolveDotNetType`과 참조 어셈블리
  카탈로그(`AssemblyCatalog`)를 재사용·확장한다. 컴파일 시점에
  타입을 못 찾으면 위치·이름·참조 안내를 적은 오류를 낸다.
- `Imports`는 생성 C#의 `using`으로 옮기되, 이름 충돌 방지를
  위해 생성 코드는 가능한 한 전체 이름을 쓴다(기존 생성 방식과
  같은 원칙). 사용자 소스의 짧은 이름과 생성 코드의 전체 이름은
  분리된다.
- 생성 C# 가독성 유지: 하이브리드 문법을 쓴 코드도 `obj/`의
  생성 파일을 열어 읽을 수 있어야 한다.

---

## 12. 적합성 테스트 계획

기존 하네스(`tests/MuseVB.Conformance`, 현재 264/264)에 하이브리드
케이스를 **추가**한다. 기존 케이스는 하나도 바꾸지 않는다.

1. **무변경 검증 (가장 중요)**
   - 기존 적합성 264케이스 + 샘플 10개 + .frm 왕복 검사가
     단계마다 전부 그대로 통과한다.
   - 새 키워드를 식별자로 쓴 코드(`Dim Try As Long`,
     `Using = 5` 등)가 계속 컴파일·동작한다.
   - `Imports`를 추가한 파일에서 기존 심볼이 .NET 타입을
     가리는지(shadowing) 확인한다.
2. **신규 문법 케이스** — 단계별 기능마다 컴파일·실행·대조.
   특히 경계: Variant↔.NET 객체 왕복, `List(Of Long)`의
   원소 타입, `Try`에서 잡은 오류의 `Err.Number`,
   `On Error` 프로시저가 부른 `Try` 프로시저의 예외 전파.
3. **오류 케이스** — 섞인 오류 처리, 없는 타입, 허용 목록 밖
   타입이 **명확한 오류**를 내는지 확인한다. 조용한 오생성
   금지는 테스트로 고정한다.
4. **샘플 추가** — 하이브리드 샘플 프로젝트 1개
   (예: `samples/13-Hybrid`: VB6 폼 + `List(Of String)` +
   `Imports` + `Try/Catch` + `WithEvents` .NET 객체).
   기존 샘플은 건드리지 않는다.

보고 방식은 기존과 같다: 단계마다 통과 수를 숫자로 보고한다.

---

## 13. 단계별 로드맵

| 단계 | 내용 | 노력 | 위험 |
|---|---|---|---|
| **H1 타입·Imports** | 문법 원본 이관, 문맥 키워드 기반, `Imports`, 제네릭 타입 선언(`List(Of T)`), .NET 타입 변수 선언·`New`, Variant에 .NET 객체, `LongLong`/`Decimal` 표기 | 중간 | 이름 풀이 충돌 — §4 순서와 무변경 케이스로 방어 |
| **H2 오류·자원** | `Try/Catch/Finally/Throw`, `On Error` 공존 규칙, `Using`, `For Each` .NET 컬렉션 확장, 문자열 보간 | 중간 | Err 동기화 경계 — 경계 케이스로 고정 |
| **H3 이벤트·람다** | `WithEvents` .NET 타입, `AddHandler/RemoveHandler`, 델리게이트 자리 람다, 제네릭 메서드 명시 타입 인자, `Long?` 검토 | 중간 | 핸들러 서명 관용 범위 |
| **H4 (결정 후)** | `Async/Await`, 제네릭 타입 선언, `Namespace` 선언 | 큼 | 별도 결정 지점 (§8) |

각 단계는 독립적으로 쓸 수 있는 상태로 끝난다. H1만 끝나도
`Dim list As New List(Of String)`이 되고, 거기서 멈춰도
완성품이다. 단계 사이 규칙은 로드맵 기존 규칙을 따른다:
앞 단계 합격 기준(§12)을 숫자로 통과하기 전에는 다음 단계를
시작하지 않는다.

---

## 14. 호환성 보장 요약 (마이그레이션 보장)

- 지금 컴파일되는 VB6 프로젝트는 하이브리드 확장 후에도
  **소스 무변경**으로 같은 의미로 컴파일된다.
- `.vbp`/`.frm` 형식은 바뀌지 않는다. 하이브리드 문법은 코드
  구간에만 나타나며, 쓰지 않으면 파일은 순수 VB6 형식 그대로다.
- `DotNet.Call/New` 등 기존 .NET 사용법은 계속 동작한다.
  새 문법은 그 위에 얹는 것이지 대체가 아니다.
- 새 키워드는 기존 식별자를 빼앗지 않는다.
- 지원하지 않는 .NET 문법은 명확한 컴파일 오류를 낸다.
  조용히 다르게 동작하는 경우는 없다.

이 보장이 깨지는 변경은 하이브리드 확장의 범위가 아니다.
그런 변경이 필요해 보이면 설계로 되돌아와 사용자 결정으로
올린다.
