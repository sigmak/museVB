[English](README.md) | [한국어](README.ko.md)

# museVB

진행 중인 프로젝트: VB6 문법에 .NET을 지원하는 쉽고 가볍고 빠른
개발 도구. VB.NET이 아니라, 기존 VB6 코드가 그대로 동작하면서
원할 때 .NET을 쓸 수 있게 하는 것이 목표다.

현재 버전: **v0.2.0** (컴파일러 방식. 로드맵 5단계는 구현됐지만
디자이너와 OCX 동작 일부는 Windows 검증이 진행 중이다 — 아래
"현재 상태" 참조)

## 프로젝트

본체는 **`compiler/`** 하나다. Visual Studio 2026에서
**`compiler/MuseVB.slnx`**를 열고 `MuseVB.IDE`를 시작 프로젝트로 실행한다.

```
compiler/                 MuseVB 컴파일러 + 디자이너 + 통합 IDE (본체)
  MuseVB.slnx                솔루션 (Visual Studio 2026)
  src/MuseVB.Runtime/        런타임 라이브러리 (내장 함수, Err, 파일 입출력)
  src/MuseVB.WinForms/       WinForms 래퍼 (VB6 컨트롤 이름/속성)
  src/MuseVB.Compiler.Core/  파서 → AST → 코드 생성 → Roslyn
  src/musevbc/               커맨드 라인 컴파일러 (.bas/.cls/.frm/.vbp)
  src/MuseVB.Designer.Core/  디자이너 코어 (헤드리스)
  src/MuseVB.Designer.UI/    디자이너 UI (캔버스, 팔레트, Object Inspector)
  src/MuseVB.Designer/       폼 디자이너 셸
  src/MuseVB.IDE.Core/       IDE 코어 (헤드리스)
  src/MuseVB.IDE/            통합 IDE (프로젝트 탐색기, 코드 편집기, Make)
  src/MuseVB.Launcher/       프로젝트에 맞는 32비트/64비트 IDE 선택
  src/MuseVB.TypeLibHelper/  OCX 타입 라이브러리 읽기 (비트수 일치)
  src/MuseVB.OcxSaveHelper/  격리된 OCX 상태 캡처 도우미
  MuseVB-ROADMAP.md          로드맵 (1 컴파일러 → 2 완성 → 3 디자이너 → 4 IDE → 5 배포)
  MuseVB-COMPILER-DESIGN.md  컴파일러 설계 문서
  DEPLOYMENT.md           배포 옵션과 크기표
  WINDOWS-CHECKLIST.md    Windows 검증 체크리스트
examples/                 샘플 프로젝트 10개
```

자세한 사용법과 현재 상태는 `compiler/README.md` 참조.

## MuseVB이란

- VB6 호환: `.frm` / `.vbp` / `.bas` / `.cls` 프로젝트를 열고 VB6 언어
  의미(`On Error`/`Resume`, `ByRef` 기본, `Variant`, 컨트롤 속성 등)를
  그대로 유지하는 것이 목표다. 호환성은 늘어나는 적합성 테스트로
  검증하고 있으며, 모든 VB6 프로젝트에 대해 아직 완성된 것은 아니다.
- .NET 지원: VB6 코드에서 .NET을 직접 쓴다. `DotNet.Call("System.IO.File", ...)`
  같은 호출은 컴파일할 때 직접 C# 호출로 바뀐다(리플렉션 없음).
- 가벼움: VB6 → C# 코드 생성 → Roslyn 컴파일. 작은 프로그램은
  프레임워크 종속으로 수백 KB 수준이다.
- 현대적인 도구: 폼 디자이너와 IDE는 VB6 복제가 아니라 델파이식
  컴포넌트 팔레트와 Object Inspector를 갖춘 현대적인 형태다.
- 외부 컨트롤: 참조로 추가한 .NET 커스텀 컨트롤과 OCX(ActiveX)는
  생성된 래퍼로 노출되며, 원래 속성·메서드·이벤트·속성 페이지를
  쓸 수 있게 하는 것이 목표다. 32비트 OCX는 win-x86 IDE/exe로
  동작한다. 디자인 타임 OCX 상태 저장은 Windows 검증이 진행
  중이라, 컨트롤이나 프로젝트에 따라 저장된 모습 그대로
  복원되지 않을 수 있다.

## 현재 상태

구현됐고 헤드리스 테스트로 검증되는 것: 컴파일러, 폼 디자이너,
통합 IDE, 배포 옵션, 설치 패키지 생성. Windows에서 아직 검증
중인 것: OCX 디자인 타임 상태 저장(기존 OCX 프로젝트를 저장된
모습 그대로 열기, 내부 편집, 저장 후 다시 열기), 설치 마법사의
설치·등록·제거 흐름, 헤드리스 테스트로 증명할 수 없는 GUI
동작. museVB는 아직 VB6를 그대로 대체하는 완성품이 아니라
진행 중인 프로젝트로 봐야 한다.

## 시작하기 (Windows)

.NET 10 SDK와 Visual Studio 2026 Community가 필요하다.

```
git clone https://github.com/sigmak/museVB.git
```

그다음 Visual Studio 2026에서 `compiler\MuseVB.slnx`를 열고
`MuseVB.IDE`를 빌드한다. win-x86과 win-x64 IDE가 함께 만들어지고,
런처가 프로젝트에 맞는 쪽을 고른다. 32비트 OCX를 쓰는 프로젝트는
win-x86 IDE와 32비트 .NET 10 Desktop Runtime이 필요하고, 그 외
프로젝트는 win-x64를 쓴다. 명령줄로 한쪽 비트수만 퍼블리시하면
(예: `compiler\` 안에서
`dotnet publish src/MuseVB.IDE -c Release -r win-x64 --self-contained false`)
그 비트수 IDE만 얻는다.

만든 프로그램 실행에는 비트수가 맞는 .NET 10 Desktop Runtime이
필요하다 (self-contained 배포는 필요 없음).

## 배경

[AvaloniaVisualBasic6](https://github.com/BAndysc/AvaloniaVisualBasic6)에서
출발해 VB6 언어와 .NET 지원을 넓혔다(v0.1, 인터프리터 방식, 테스트 522개).
만든 exe가 무거운 문제를 해결하기 위해 컴파일러 방식으로 다시
설계했고(v0.2.0), 기존 파서와 테스트가 명세 역할을 한다.
v0.1 인터프리터 프로젝트는 2026-12-14에 정리했고, 옛 히스토리는
[museVB7-legacy](https://github.com/sigmak/museVB7-legacy) 저장소에 남아 있다.
Visual Basic 이름과 아이콘 등의 권리는 Microsoft에 있다.
