# MuseVB Windows 검증 체크리스트 (v0.2.0)

Linux에서는 컴파일·크기·헤드리스 코어까지만 검증됐다. 아래는
Windows 10/11에서 직접 확인해야 하는 항목을 한곳에 모은 것이다.
이 문서가 기존에 흩어져 있던 체크리스트를 대신한다.

## 준비

- [ ] .NET 10 Desktop Runtime 설치 (IDE와 만든 프로그램 실행용)
- [ ] (배포 옵션 single-file/self-contained를 쓸 때만) .NET 10 SDK 설치
- [ ] 릴리스 zip `MuseVB-v0.2.0-win-x64.zip`을 풀거나, 저장소에서
      `compiler\package-release.ps1` 실행
- [ ] Visual Studio 2026 Community에서 `compiler\MuseVB.slnx`가
      오류 없이 열리는지 (선택)

## IDE 첫 실행

- [ ] `MuseVB.IDE.exe` 실행 → 시작 대화상자가 뜬다 (왼쪽 최근
      프로젝트, 오른쪽 새 프로젝트 만들기). 최근 프로젝트를
      클릭/더블클릭하면 바로 열리고, 파일이 없어진 항목은
      목록에서 사라져 있다. Enter로도 열리고 Delete로 목록에서
      지울 수 있다
- [ ] 대화상자를 취소하면 종료되지 않고 빈 IDE가 열린다.
      File ▸ New/Open/Recent가 동작하고, 빈 IDE를 닫으면 종료된다
- [ ] 대화상자의 "Open Existing…"으로 기존 `.vbp`를 열 수 있다
- [ ] 참조 파일이 없는 `.vbp`를 열면 누락 파일 목록이 뜬다
- [ ] 같은 이름 프로젝트가 있는 폴더에 새로 만들면 덮어쓸지 묻고,
      취소하면 기존 파일이 그대로다
- [ ] 오른쪽 Toolbox가 항상 보인다 (View ▸ Toolbox / Ctrl+Alt+X
      토글). 디자인 탭이 아닐 때는 안내 문구가 뜬다
- [ ] Toolbox 모든 항목 글자 앞에 자기 아이콘이 있다
      (Standard/Additional/.NET/Dialogs 전부, 그룹별 색상 글리프).
      배율 150%/200%에서도 아이콘이 흐리지 않고 선명하다
      (DPI 픽셀 크기로 다시 그림). 상단 검색에 "tree"를 치면
      TreeView만 아이콘과 함께 남고, 지우면 전체가 돌아온다.
      항목을 클릭하면 선택 표시가 남고 hover 표시와 겹치지 않는다
- [ ] 참조로 추가한 .NET 커스텀 컨트롤은 원래
      ToolboxBitmap 아이콘이 도구상자에 뜨고, 아이콘이 없는
      컨트롤은 이름 이니셜 타일(둥근 사각형)이 뜬다. OCX 항목은
      .ocx 아이콘/비트맵이 뜨거나 이니셜 다이아몬드 타일이 뜬다
      (빈칸인 항목이 없다)
- [ ] 창이 흐리지 않다 (배율 125%/150%에서도 확인, PerMonitorV2)
- [ ] 최근 프로젝트 메뉴가 동작한다 (두 번째 실행부터).
      탐색기/오른쪽 패널 너비, Toolbox/인스펙터 분할 높이,
      출력 패널 높이, Toolbox 표시 여부, 접힌 도구상자 그룹을
      바꾸고 IDE를 다시 열면 그대로 복원된다. 작은 창/다른
      모니터에서도 문서 영역이 사라지지 않는다

## 새 프로젝트 → 디자인 → 코드 → Make → 실행 (명령줄 없이)

- [ ] Standard EXE 템플릿으로 새 프로젝트 생성
- [ ] 시작 직후(탭을 바꾸지 않은 상태) Toolbox에서 도구를
      클릭해 선택한 뒤 폼을 클릭/드래그해 컨트롤을 배치하면
      Object Inspector에 속성이 뜬다
- [ ] 팔레트 VB6식 배치: 항목 클릭만으로는 추가되지 않고 도구
      선택 표시 + 폼 위 십자 커서가 된다. 폼을 드래그하면 그린
      위치·크기로, 그냥 클릭하면 기본 크기로 배치되고, 배치
      후에는 Pointer(선택 도구)로 돌아온다. 항목 더블클릭은
      기본 크기로 중앙 배치. Esc/우클릭/Pointer 클릭은 선택
      취소. Frame 안에 그리면 Frame 자식이 되고, 기존 컨트롤/
      OCX 위에서 그려도 그 안에 중첩되지 않고 폼에 배치된다.
      팔레트에서 폼으로 드래그-드롭도 된다. 도구상자 그룹
      헤더 클릭으로 접기/펴기, 검색 중에는 결과 그룹이 펴져
      보인다
- [ ] 컨트롤을 클릭만 하면 제자리에서 선택만 된다 (튀지 않는다).
      드래그하면 마우스 이동량만큼 정확히 움직인다
- [ ] 컨트롤 드래그 이동/크기 조절, 8방향 핸들, 정렬 가이드선
- [ ] 크기 조절 잡기 쉬움: 핸들(9px)뿐 아니라 선택 테두리 전체
      (안팎 8px 밴드)와 모서리 주변에서 크기 조절 커서가 안정적으로
      뜨고, 잡아 끌면 커서가 고정된 채 W×H 크기 표시가 따라온다.
      줌 50%에서도, 배율 150%에서도 잡기 어렵지 않다. 폼 테두리도
      같은 방식으로 크기 조절된다. 드래그 중 Esc를 누르면 원래
      크기로 돌아가고 undo 단계가 남지 않는다
- [ ] 고무줄 다중 선택, 정렬, z-order, 복제/삭제, undo/redo
- [ ] 줌 50–200%에서 캔버스가 깨지지 않는다
- [ ] Object Inspector: 헤더에 선택 컴포넌트 이름/타입 표시,
      값 셀 클릭으로 바로 편집, 속성·이벤트 검색, 카테고리
      (Layout/Appearance/Behavior/Data/Misc) 접기/펴기, 설정된
      값 굵게 표시, 콤보 셀, 숫자 스핀, 색상 스와치+대화상자,
      Font 행 더블클릭 폰트 대화상자, Events 탭 더블클릭 →
      핸들러 이동. 편집하면 캔버스에 즉시 반영되고 더티 표시
- [ ] Toolbox .NET 그룹: TreeView/ListView/DateTimePicker/
      NumericUpDown/RichTextBox/ProgressBar/TrackBar/MonthCalendar
      추가·선택·드래그·속성 편집이 되고 Make 후 실행된다
- [ ] TabControl 추가 시 TabPage 2개가 생기고, 페이지 안에
      컨트롤을 넣어 실행하면 탭 전환이 된다
- [ ] TabControl을 클릭해 선택·드래그·크기 조절해도 예외 없이
      동작한다 (선택 프레임/그립은 오버레이에 표시; 2026-12-13
      "TabControl에 Panel을 추가할 수 없습니다" 크래시 수정 확인).
      탭 헤더 위로 컨트롤을 드래그해 놓으면 선택된 페이지 안에
      들어간다. 디자이너 예외가 나도 메시지+Output 로그 후
      IDE가 계속 실행된다
- [ ] SplitContainer 추가 시 패널 2개가 생기고, 패널 안에
      컨트롤을 넣어 실행하면 스플리터 드래그가 된다
- [ ] ToolStrip/StatusStrip에 버튼/라벨을 추가하면 스트립 안에
      표시되고 클릭 핸들러가 동작한다
- [ ] NotifyIcon/대화상자 추가 시 폼 아래 컴포넌트 트레이에
      표시되고, 코드에서 ShowDialog()가 동작한다. 트레이 항목(CommonDialog/ADO/NotifyIcon/커스텀
      비주얼 아님)은 도구 선택 후 폼/트레이 클릭으로, Menu는
      폼/기존 메뉴 클릭으로, TabPage/ToolStripButton/StatusLabel은
      부모(TabControl/스트립) 클릭으로 배치된다. Timer는 그린
      크기와 무관하게 고정 크기다
- [ ] 컨트롤 더블클릭 → 코드 탭으로 이동해 핸들러 스텁 생성
- [ ] 코드 편집기: 구문 강조, 줄 번호, 찾기/바꾸기(Ctrl+F/H),
      줄 이동(Ctrl+G), 개체/프로시저 드롭다운
- [ ] 디자인/코드 탭 전환 (F7 / Shift+F7)
- [ ] F5 실행 → 만든 프로그램 창이 뜬다
- [ ] Make → 폴더를 골라 exe 생성, 경로/크기 보고 확인
- [ ] `bin/`에는 실행 파일만 있고(생성 .cs 없음), 중간 산출물은
      프로젝트 옆 `obj/`에 있다. 프로젝트 속성 "Keep generated
      C#"를 켜면 .cs가 출력 폴더에 남는다
- [ ] 일부러 문법 오류를 내고 오류 목록 더블클릭 → 파일/줄로 점프
- [ ] 프로젝트 속성: 이름/exe 이름/시작 폼/배포 형태 변경 후
      Save All → 다시 열면 유지된다
- [ ] 프로젝트 속성 버전 정보: 파일 버전, 설명/회사/제품/저작권
      입력 → Make → **Project1.exe** 파일 속성 > 자세히에 파일
      설명/파일 버전/제품 이름/제품 버전/저작권/회사가 표시된다
      (framework 기본 모드 포함; single-file/self-contained도
      동일). ExeName을 바꿨으면 바뀐 이름의 exe에서 확인한다.
      .vbp에 MajorVer/VersionCompanyName 등 VB6 키로 저장된다
- [ ] 자동 증가 켜고 Make를 두 번 하면 버전이 1.0.1 → 1.0.2로
      올라가고 .vbp RevisionVer가 갱신된다. 빌드 실패 시에는
      오르지 않는다

## Dock/Anchors + 상태 표시줄 (2026-12-13)

- [ ] 아무 비주얼 컨트롤이나 선택하면 Object Inspector Layout에
      Dock 콤보(None/Top/Bottom/Left/Right/Fill)와 Anchors 행이
      보인다 (Label/TextBox/Frame/TreeView/커스텀 컨트롤 포함;
      폼 자체·Timer·메뉴에는 없다)
- [ ] Dock=Top으로 바꾸면 컨트롤이 폼 위쪽에 붙어 너비가 폼을
      따라가고, 폼 크기를 바꾸면 함께 늘어난다. Fill 컨트롤은
      남은 공간을 차지한다. 여러 개를 도킹하면 순서대로 쌓인다
- [ ] Dock된 컨트롤은 드래그해도 움직이지 않고(선택만), 자유로운
      쪽 변(Top 도킹이면 아래 변)에서만 크기 핸들/커서가 뜨며
      Fill은 크기 핸들이 없다. Dock=None으로 되돌리면 원래대로
      드래그/크기 조절이 된다
- [ ] Anchors 행의 +를 클릭하면 Top/Bottom/Left/Right 체크박스
      하위 행이 펼쳐지고, 체크를 바꾸면 요약(`[Top, Left]`)이
      갱신되며 -로 접힌다. 검색창에 Anchors를 치면 펼쳐져 보인다
- [ ] Anchors에 Right+Bottom을 켜고 폼 크기를 바꾸면 컨트롤이
      오른쪽 아래 모서리를 따라 움직인다. Left+Right를 켜면
      너비가 함께 늘어난다
- [ ] Dock을 설정하면 Anchors 행이 회색으로 비활성화되고
      툴팁으로 이유가 보인다. Dock=None이면 다시 편집된다
- [ ] Make 후 실행해 폼 크기를 바꿔도 디자인 화면과 같은
      Dock/Anchors 동작을 한다
- [ ] 폼/코드 탭 영역 하단 문서 상태 표시줄에 문서 이름과
      `Ln x, Col y`, Insert, CRLF, UTF-8, VB6 세그먼트가 보이고,
      캐럿 이동/선택(선택 글자 수 표시)/문서 전환/디자인 탭
      전환을 따라 갱신된다. 디자인 탭에서는 선택 컨트롤 요약 +
      CRLF/인코딩만 보인다. IDE 맨 아래 바에는 메시지+Git만
      남는다 (탐색기/도구상자/인스펙터 도킹이 깨지지 않는다)
- [ ] Insert 키를 누르면 세그먼트가 Overwrite로 바뀌고 실제로
      글자가 덮어써진다 (줄 끝에서는 삽입). 세그먼트 클릭으로도
      토글된다. 다른 문서로 바꿔도 모드가 유지된다
- [ ] CP949/CRLF 레거시 VB6 프로젝트를 열면 상태 표시줄에
      `ANSI (CP949)`와 CRLF가 뜨고 한글 캡션/주석이 깨지지 않으며,
      수정 후 저장해도 파일이 CP949/CRLF 그대로다 (메모장으로
      확인). Make도 한글 그대로 컴파일된다
- [ ] 인코딩 세그먼트 클릭 → UTF-8로 변환 → 더티 표시 → 저장
      하면 파일이 UTF-8로 바뀌고 세그먼트도 바뀐다. 줄바꿈
      세그먼트 클릭으로 CRLF↔LF 변환도 마찬가지다
- [ ] CP949로 표현할 수 없는 문자(예: ₩, 이모지)가 든 파일을
      ANSI (CP949)로 변환하려 하면 거부 메시지와 함께 문자가
      표시되고 파일은 바뀌지 않는다
- [ ] Git 브랜치/변경 수 세그먼트가 IDE 맨 아래 바에 계속
      표시된다

## 외부 DLL/OCX 참조 + 커스텀 컨트롤

- [ ] 탐색기에 References 노드가 보이고, Project ▸ Add
      Reference… 대화상자가 .NET / COM·OCX / Current 탭으로 뜬다
- [ ] .NET 탭에서 WinForms 컨트롤이 든 dll을 고르면 어셈블리
      이름/버전과 컨트롤 목록이 뜨고(컨트롤 미리 체크), OK하면
      도구상자 Custom 그룹(Standard 바로 아래, 자동 스크롤)에
      나타난다. 탭을 오가도 체크가 유지되고, Cancel하면 아무것도
      바뀌지 않는다
- [ ] Custom 컨트롤을 폼에 올리면 실제 컨트롤 모양으로 그려지고,
      Object Inspector에 그 타입의 속성/이벤트가 뜬다. 속성 변경이
      캔버스에 반영되고, 더블클릭하면 핸들러 스텁이 생긴다
- [ ] Make → exe 실행 시 커스텀 컨트롤이 동작하고, 참조 dll이
      bin/에 함께 있다. 다른 폴더로 복사해도 실행된다
- [ ] 참조 dll을 지우거나 이름을 바꾸면 디자이너에 이름 적힌
      플레이스홀더가 뜨고 IDE가 죽지 않는다. Make는 참조 없음
      오류를 명확히 낸다
- [ ] 코드에서 `DotNet.Call("내.타입", "메서드", ...)`로 참조
      어셈블리 타입을 호출해 동작한다
- [ ] COM/OCX 탭을 열면 설치된 OCX/DLL 목록이 즉시 뜬다
      (2026-12-14: 메모리/디스크 캐시 + IDE 시작 시 백그라운드
      레지스트리 갱신; 이미 쓰는 항목 미리 체크, 매번 로딩
      대기 없음). IDE 재시작 후 첫 열람도 즉시인지 확인
- [ ] COM/OCX 탭을 열면 잠시 후 등록된 COM/OCX 목록이 뜬다
      (이름/버전/32-bit·64-bit 표시/경로). MSCOMCTL.OCX 같은
      32비트 OCX가 32-bit로 보이고, 검색(예: "common controls")과
      Controls only 토글이 동작한다. 체크 → OK →
      찾아보기 없이 참조가 추가되고 도구상자 Custom 그룹에
      나타나며, 다시 열면 미리 체크되어 있고 OCX 이름/경로 칸도
      채워져 있다. 검색/필터를 바꿔도 체크가 사라지지 않고,
      체크 해제 → OK하면 참조와 도구상자 항목이 함께 사라진다.
      Cancel하면 기존 설정 그대로다. .vbp에
      Object={GUID}#버전#0; 전체경로 줄이 생긴다
- [ ] COM/OCX 탭에서 .ocx를 등록하면 Custom 그룹에 coclass마다
      항목이 뜨고, 폼에 올리면 실제 컨트롤이 그려진다
      (플레이스홀더 아님). 단, 32비트 OCX는 IDE도 win-x86으로
      실행해야 한다(아래 ActiveX 호스팅 항목 참조)
- [ ] 참조 대화상자를 열면 설치된 DLL/OCX 목록이 탭을 오가지
      않아도 바로(로딩 표시 후) 뜨고, 탭 제목에 개수가 보인다.
      대화상자 크기를 바꿀 수 있고, 목록에 가로/세로 스크롤바가
      있으며, 긴 파일명/경로는 스크롤하거나 마우스를 올리면
      툴팁으로 전체가 보인다
- [ ] 프로젝트 속성 대화상자가 General/Build/Version Information
      탭으로 나뉘고, 크기를 바꾸거나 배율을 올려도 필드가
      잘리지 않는다
- [ ] **Farpoint Spread 8.0 (OLEDB) 32비트 OCX**를 등록 목록에서
      선택하고 OK를 눌러도 IDE가 죽지 않는다 (2026-12-13
      ExecutionEngineException 재확인: x64 IDE에서 선택→OK,
      도구상자 Custom 그룹에 fpSpread 항목이 뜨고, 폼에 올리면
      플레이스홀더+win-x86 안내가 뜬다. x86 IDE로 다시 열면
      실제 Spread 그리드가 그려지고 MaxCols/MaxRows 등 속성이
      인스펙터에 뜬다)
- [ ] **Farpoint Spread FPSPRU80 타입 라이브러리 모델 로드**
      (2026-12-13 재확인: win-x86 헬퍼가
      `Internal CLR error 0x80131506` /
      `MngdSafeArrayMarshaler`에서 죽어 FPSPRU801이
      플레이스홀더로만 보이던 문제 수정 — `ITypeInfo::GetNames`의
      BSTR* 배열을 SAFEARRAY로 마샬링하던 선언을 고침).
      x86 IDE에서 FPSPRU80 참조를 추가하면 헬퍼가 죽지 않고
      모델이 로드돼 도구상자에 fpSpread 항목이 뜨고, 폼에
      올리면 실제 Spread가 그려지며, 열거형
      (ScrollBars 등)/속성/이벤트가 인스펙터에 뜬다.
      Output에 "type-library helper crashed"가 없어야 한다
- [ ] **Farpoint Spread 전체 기능**: 폼의 Spread에서
      MaxCols/MaxRows를 인스펙터로 바꾸고, 코드에서
      `spr.Col = 1`, `spr.Row = 1`, `spr.Text = "hello"`가
      동작하고, LeaveCell/EditMode 등 이벤트 핸들러가
      파라미터와 함께 호출되며, 우클릭 Properties...로
      Spread 자체 속성 페이지가 열린다. 열거형 속성
      (예: ScrollBars)이 인스펙터 콤보에 이름으로 뜨고,
      코드에서 상수 이름을 쓸 수 있다.
- [ ] **속성 페이지 동기화**: Spread 속성 페이지에서 값을
      바꾸고(예: MaxCols/행 높이/폰트) 확인을 누르면 문서가
      dirty가 되고 Output에 "property-page edits synced"
      로그가 뜬다. 인스펙터에 새 값이 보이고, 저장 후 폼을
      다시 열어도(그리고 Make한 exe에서도) 바뀐 값이
      유지된다. .frm 옆에 .frx가 생기고 OleObjectBlob
      참조가 들어간다. 실행 취소 한 번으로 동기화 전
      상태로 돌아간다. 동사(About/커스텀 디자이너)로 바꾼
      값도 같은 방식으로 동기화된다.
- [ ] **속성 페이지 동기화 회귀** (2026-12-14: 모델 비교
      동기화가 fpSpread 기본값·휘발성 상태 약 300개를
      .frm에 쓰고, 폰트 창을 닫으면 ActiveCol 재적용 실패로
      플레이스홀더가 되던 문제 수정 — 다이얼로그 전
      스냅샷과 비교해 바뀐 값만 저장). x86 IDE에서
      fpSpread 우클릭 메뉴의 디자이너/속성 페이지와 폰트
      창을 열고 닫아도 실제 Spread가 그대로 떠 있고,
      Output 동기화 로그에는 실제로 바꾼 속성만 나열되며
      (ActiveCol/hWnd/Action 등 없음), 아무것도 안 바꾸고
      닫으면 문서가 dirty가 되지 않는다. 이미 오염된
      .frm(ActiveCol 등 저장됨)을 열어도 실제 Spread로
      열린다.
- [ ] **fpSpread 팝업 메뉴 동사 + 동기화 반복** (2026-12-14
      재확인: Properties...만 폰트 창이 뜨고 다른 메뉴는
      반응이 없으며 TypeOwnerDrawStyle 동기화/OleObjectBlob
      캡처 실패 로그가 반복되던 문제 수정 — DoVerb에 실제
      IOleClientSite를 전달하고, OLEIVERB_PROPERTIES(-7,
      Spread 자체 디자이너)를 범용 속성 프레임보다 우선하며,
      디자인 타임 적용이 실패한 속성은 기억해 재동기화하지
      않고, 블롭 캡처 실패는 한 번만 시도/기록한다). x86
      IDE에서 fpSpread 우클릭 후 각 메뉴(Cut/Copy/Paste/
      Delete, Bring to Front/Send to Back, Lock, Properties
      동사/About 등 동사, Properties)를 골라 각각 실제로
      실행되는지(Spread 디자이너/About 창이 뜨는지), 메뉴를
      여러 번 골라도 TypeOwnerDrawStyle 동기화 로그와
      OleObjectBlob 캡처 실패 로그가 반복되지 않고 문서가
      dirty가 되지 않는지 확인
- [ ] **vaSpread 쓰기 전용 속성** (2026-12-14: BlockMode/
      CellType/Type*/Print* 등 약 130개가 속성 페이지 동기화
      때마다 0x80020009 읽기 실패 로그를 속성별로 찍던 문제
      수정 — 관찰된 쓰기 전용 속성은 기억해 다시 읽지 않고
      요약 한 줄만 기록; IPersistPropertyBag vtable
      (GetClassID 슬롯 누락) 수정으로 가방 폴백이 실제로
      동작하고, 블롭 저장은 clear-dirty로 한 번 재시도).
      x86 IDE에서 vaSpread 우클릭 동사/속성 페이지를 열고
      닫으면 Output에 쓰기 전용 요약 한 줄만 뜨고, 두 번째
      열기에서는 그 로그도 없으며, 셀 서식 등 내부 디자이너
      변경이 저장·재열기 후 유지되는지(블롭/가방 캡처 성공
      여부) 확인. F5/만든 exe에서는 셀 선택·편집 등 내부
      조작이 정상 동작하는지 확인
- [ ] DLL/OCX를 선택하고 OK를 눌러도 IDE가 죽지 않는다
      (2026-12-13 StackOverflow 수정 재확인: .NET dll 선택→OK,
      등록된 OCX 체크→OK, .ocx 찾아보기→Add→OK 각각, 폼 디자인
      탭이 열린 상태에서도). OK를 빠르게 두 번 눌러도 한 번만
      적용된다

## 실제 ActiveX(OCX) 호스팅 + 비트수

준비: 알려진 32비트 OCX 하나(예: MSFLXGRD.OCX/MSCOMCTL.OCX,
Farpoint Spread 8.0)를 등록한다(regsvr32, 32비트 OCX는
SysWOW64의 regsvr32). 32비트 .NET 10 Desktop Runtime을
설치한다. **32비트 OCX는 win-x86 IDE에서 쓴다**: 릴리스
패키지의 `win-x86/MuseVB.IDE.exe`를 실행하거나, x64 IDE에서
32비트 OCX 프로젝트를 열 때 뜨는 "win-x86 IDE로 다시 열까요?"
안내에서 예를 누른다(소스 트리에서는 x86 IDE를 publish한 뒤
같은 프로젝트로 다시 연다). 만든 exe는 win-x86이며 대상 PC에
32비트 .NET 10 Desktop Runtime + OCX 등록이 필요하다.

- [ ] **OCX 미설치/미등록 PC에서 만든 exe 실행**
      (2026-12-14 재확인: F1Book OCX가 없는 PC에서 단일 파일
      exe가 원시 JIT COMException 0x80040154 대화상자로 죽던
      문제 수정). 이제 한글 안내(컨트롤/CLSID/OCX 파일/비트수/
      SysWOW64 regsvr32 명령)가 한 번 뜨고, 폼은 열리며,
      컨트롤 자리에는 자리표시자가 그려지고 프로그램은 계속
      실행되어야 한다
- [ ] 32비트 OCX 참조를 추가하면 도구상자 Custom 그룹에
      coclass별 항목(예: MSFlexGrid)이 뜬다. 폼에 올리면 실제
      그리드가 그려진다(회색 플레이스홀더 아님)
- [ ] **x86 IDE에서 32비트 OCX(Farpoint Spread 8.0 포함)가
      실제 컨트롤로 뜬다** (2026-12-13 재확인: x86 IDE에서도
      플레이스홀더 사각형만 보이던 문제 수정 — 타입 라이브러리
      헬퍼가 PATH의 64비트 dotnet으로 실행돼 모델이 안 읽히던
      것). Output 패널에 "ActiveX: hosting real control …" 로그가
      남는다. 플레이스홀더가 뜨면 사각형 안에 구체적 이유
      (비트수 양쪽 값/CLSID/타입 라이브러리 로드 오류/활성화
      HRESULT)가 적혀 있고 Output에도 같은 내용이 남는다 —
      이유 없는 사각형이면 버그다
- [ ] **fpSpread 활성화 실패 진단** (2026-12-13 재확인:
      x86 IDE에서 fpSpread가 "registered, but this process is
      32-bit and an in-process OCX must match the host bitness"
      라는 잘못된 비트수 추측 메시지로 실패하던 문제 수정).
      이제 디자이너는 호스트를 부모에 앉힌 뒤(EndInit 후)
      생성을 강제하고, 라이선스 키(HKCR\Licenses\<CLSID>)를
      AxHost에 전달한다. 실제 Spread가 그려져야 한다. 그래도
      플레이스홀더면 이유에 서버 비트수+프로세스 비트수 양쪽,
      등록 서버 경로/레지스트리 뷰, HRESULT(예: 0x80040112
      CLASS_E_NOTLICENSED = 라이선스, 0x8007007E = 의존 DLL
      없음)가 적혀 있어야 한다 — 그 문구를 그대로 알려주면
      원인을 바로 좁힐 수 있다
- [ ] **fpSpread 디자이너 열기 크래시** (2026-12-13 재확인:
      x86 IDE로 프로젝트를 열면 `Internal CLR error 0x80131506` /
      `MngdSafeArrayMarshaler`가
      `VbAxHost IDispatch.GetIDsOfNames ← FlushQueue ←
      AxHost.EndInit`에서 발생해 IDE가 죽던 문제 수정 —
      `GetIDsOfNames`의 `string[]`/`[Out] int[]` 선언이
      SAFEARRAY로 마샬링되던 것을 LPOLESTR*/DISPID* 수동
      버퍼로 교체하고, IEnumConnectionPoints.Next/IStream
      Read·Write/IEnumVariant.Next의 배열 파라미터도 전부
      같은 방식으로 교체). x86 IDE에서 fpSpread가 있는
      프로젝트를 열면 죽지 않고 실제 Spread가 그려지며,
      큐에 쌓인 디자인 타임 속성(위치/크기 등)이 적용된다
- [ ] **fpSpread extender 속성** (2026-12-14 재확인: 실제
      호스팅은 시작됐지만 "FPUSpreadADO.fpSpread has no member
      'Height' (0x80020006)"로 활성화 실패 처리되던 문제 수정 —
      Height/Width/Left/Top/Visible/TabIndex/Tag/Name/Container
      등은 컨테이너가 제공하는 extender 속성이라 OCX에
      IDispatch로 보내면 안 된다. VB6/VS도 컨테이너에서
      처리한다). x86 IDE에서 fpSpread 폼을 열면 실제 Spread가
      .frm의 위치/크기대로 그려지고, 코드에서
      `fpSpread1.Height = 2400`, `fpSpread1.Visible = False`가
      호스트 bounds(twips)/Visible로 동작한다. 타입 라이브러리에
      없는 .frm 속성은 Output에 "has no member … skipped" 로그만
      남고 활성화는 실패하지 않는다
- [ ] **fpSpread 드래그 이동 + 우클릭 메뉴** (2026-12-14 재확인:
      실제 Spread가 표시되고 크기 조절은 되지만 마우스 드래그로
      이동이 안 되던 문제 수정 — OCX 자체 창이 마우스 메시지를
      가져가 디자이너 드래그가 시작되지 않았다. 이제 디자이너가
      메시지 필터로 가로채 선택/이동/더블클릭/우클릭을 처리하고
      OCX는 디자인 타임에 동작하지 않는다). x86 IDE에서
      fpSpread를 마우스로 끌어 이동할 수 있고(그리드 스냅/가이드
      표시), 클릭만 하면 선택만 되고 움직이지 않으며, 드래그 중
      Esc를 누르면 원래 위치로 돌아온다. 더블클릭하면 기본
      이벤트 핸들러로 이동한다. 우클릭하면 팝업 메뉴(Cut/Copy/
      Paste/Delete, Bring to Front/Send to Back, Lock, OCX
      Properties.../동사(About 등), Properties)가 뜨고,
      Properties...는 Spread 자체 속성 페이지를, 동사는 해당
      디자이너 창을 연다. 표준/.NET 커스텀 컨트롤과 폼 빈 곳
      우클릭도 같은 메뉴가 뜬다. Lock한 컨트롤은 드래그/크기
      조절이 안 되고, Ctrl+X/C/V 잘라내기/복사/붙여넣기가
      동작한다(붙여넣기는 새 이름+한 그리드 오프셋)
- [ ] **fpSpread 팝업 메뉴 선택 + 드래그 감각** (2026-12-14
      재확인: 우클릭 팝업에서 메뉴를 고르면
      ObjectDisposedException(ContextMenuStrip)이 뜨던 문제 수정
      — WinForms는 항목 Click보다 Closed를 먼저 발생시키는데
      Closed에서 메뉴를 Dispose하고 있었다. 이제 Dispose는
      Click 전달 뒤로 미뤄진다. 드래그는 제스처 중 디자이너가
      마우스를 소유해 화면 좌표로 추적하므로 표준 컨트롤과
      동일하게 동작한다). x86 IDE에서 fpSpread 우클릭 후 각
      메뉴(Cut/Copy/Paste/Delete, Bring to Front/Send to Back,
      Lock, Properties.../동사, Properties)를 골라 예외 없이
      실행되는지, 선택해 크기 조절 핸들이 표시된 상태에서
      컨트롤 안쪽 아무 곳이나 잡고 끌면 일반 컨트롤처럼
      부드럽게 이동하는지(안쪽에서는 이동 커서, 가장자리/핸들
      에서는 크기 조절 커서), 클릭만 하면 선택만 되고, 드래그
      중 Esc는 원래 위치로 돌아오는지 확인. 표준 컨트롤
      우클릭 메뉴 선택도 같은지 확인
- [ ] **OCX 이동 십자 커서 통일 + 디자인/런타임 구분**
      (2026-12-14 재확인: OCX마다 십자 이동 아이콘이 생기는
      것과 안 생기는 것이 있고, 안 생기는 것은 움직일 수도
      없었다 — WM_SETCURSOR를 OCX가 답해 커서를 되돌리거나,
      OCX 창이 호스트 래퍼의 자식이 아니면 마우스 소유자를
      놓쳤다. 이제 컨트롤 영역 전체를 기하학적으로 디자이너가
      소유한다). x86 IDE에서 서로 다른 OCX 몇 개를 올려
      선택 전/후 모두 안쪽에서 십자 이동 커서가 뜨고, 클릭
      한 번으로 선택+드래그 이동이 같은 동작으로 되는지,
      가장자리/핸들에서는 크기 조절 커서인지 확인. 디자인
      타임 클릭/드래그는 선택/이동만 되고, OCX 더블클릭
      또는 우클릭 "내부 편집"으로 내부 편집 모드에 들어가면
      주황 테두리+힌트가 뜨고 셀 선택/편집/스크롤/키보드가
      OCX로 가며, Esc/바깥 클릭으로 나가면 동기화(dirty,
      undo 1단계)되는지 확인. F5/만든 exe에서는 OCX
      내부 조작이 전부 동작한다. (2026-12-14 F1Book: 내부
      편집에서 스크롤바만 되고 셀/헤더/시트 탭이 안 되던
      문제 — 진입 시 OLE in-place+UI 활성화(-5/-4)+UIDead
      알림+OCX 창 포커스를 하도록 수정. F1Book 내부 편집에서
      셀 클릭 선택, 헤더, 시트명 탭 전환, 키보드 입력이
      되는지 재확인. 2026-12-14 후속: 내부 편집/디자이너
      창에서 입력하고 빠져나와 다시 들어가면 반영이 안 되던
      문제 — 진입 스냅샷의 블롭 캡처 실패/빈 결과가 종료
      캡처를 건너뛰게 하던 게이트와 실패 영구 캐시를 제거하고,
      종료 동기화를 UIDeactivate 전에 하도록 수정. F1Book
      내부 편집에서 셀 입력 → Esc/바깥 클릭 → 재진입 시
      입력이 남아 있는지, 디자이너 창 입력도 같은지,
      저장 후 다시 열어도 유지되는지 재확인. 2026-12-14
      재후속: fpSpread 로그에서 IPersistStream Save가
      E_FAIL(0x80004005)로 보여 IPersistStorage →
      스트림 → IPersistPropertyBag → IPersistFile 폴백
      체인과 시도별 로그(인터페이스/HRESULT/바이트/지문),
      재구성 시 라이브 호스트 보존을 추가. fpSpread/F1Book
      내부 편집 입력 → 종료 → 재진입 유지와, Output 로그의
      persist 캡처 줄에서 어느 인터페이스가 상태를 맡았는지
      재확인. 2026-12-14 재재후속: 내부 편집 진입 시 IDE
      종료가 IID 수정 후에도 재발 — 전체 COM 선언 감사에서
      IPicture가 IDispatch 베이스 없이 선언돼 SaveAsFile이
      SelectPicture 슬롯을 호출하던 것과 EXCEPINFO 지연
      채움 포인터 읽기를 수정하고, 위험한 COM 호출 직전마다
      `%LOCALAPPDATA%\MuseVB\ocx-breadcrumb.log`에 fsync로
      한 줄씩 남기게 함. 그래도 종료되면 그 파일의 마지막
      줄이 정확한 호출을 가리키므로 그 줄을 알려줄 것.
      2026-12-15: MSACAL.Calendar에서 같은
      AccessViolation이 재발해 원인이 ComImport 상속
      미반영(Save가 빈 스트림 Load 슬롯 호출)으로 확정,
      영속성 인터페이스 5개와 IPicture를 평탄화함.
      MSACAL 내부 편집 진입 시 AV/종료가 없는지,
      fpSpread/F1Book 내부 편집 입력이 종료·재진입과
      저장·재열람 후에도 남는지, Output persist: 줄에
      실제 Save 성공(인터페이스/바이트)이 찍히는지 재확인.
      그래도 fault하면 브레드크럼 마지막 줄과 persist:
      줄을 알려줄 것. 2026-12-15 후속: 평탄화 후에도
      F1Book 내부 편집 진입에서 ExecutionEngineException
      재발, 브레드크럼 마지막 줄
      `IPicture.SaveAsFile('MouseIcon')` — 빈 그림
      (PICTYPE_NONE/핸들 0) 캡처를 건너뛰는 가드와 호스트
      단위 차단 추가. F1Book 내부 편집 진입이 예외 없이
      되는지 재확인, 그래도 fault하면 브레드크럼 마지막
      줄(GetType/GetHandle/SaveAsFile)을 알려줄 것.
      2026-12-15 후속 2: 같은 예외가
      IPersistStreamInit.Save 줄에서 재발해 스트림 Save를
      원시 포인터 OleSaveToStream(AxHost 경로)으로 교체,
      양쪽 브랜치 푸시 완료. 2026-12-15 후속 3:
      OleSaveToStream 줄에서도 재발해, 진입 스냅샷은
      스칼라만(블롭 Save 없음), 종료/속성 페이지·verb
      닫힘 캡처는 UIDeactivate 후로 옮김. 후속 4:
      진입해도 스크롤바만 움직이고 Esc 종료 캡처에서
      재발해, 내부 편집 동안 ambient UserMode=True로
      뒤집고 종료 캡처 후 복원, 캡처는 property bag
      우선(완전하면 스트림 Save 미호출)으로 변경.
      후속 5: 셀 편집은 됐지만 불완전한 가방이 스트림
      체인으로 폴백한 Esc 종료에서 재발해, 디자이너
      종료/닫힘 캡처에서 인프로세스 stream/storage/file
      Save를 완전히 제거하고 property bag 전용으로
      변경(불완전한 가방 수용+버려진 이름 로그, 가방
      없으면 캡처 건너뜀+저장 블롭 유지). Esc 종료
      예외 없음과 셀 입력 유지(세션 내/저장·재열람)를
      재확인할 것.
      F1Book/MSACAL 내부 편집에서 셀 이동/입력/시트 탭이
      되는지, Esc 종료가 예외 없이 되는지, 진입이 예외 없이
      되는지, 셀 입력이 종료·재진입과 저장·재열람 후
      남는지, 무편집 진입·종료 시 dirty가 없는지 재확인.
      그래도 fault하면 브레드크럼 마지막 줄과 Output
      persist: 줄을 알려줄 것. 2026-12-15 후속 8:
      Esc/Close는 됐지만 내부 편집 수정이 Save All ->
      닫기 -> 재열람에서 초기화돼, 벤더 저장 메서드
      (F1Book Write/Read, fpSpread SaveToFile/
      LoadFromFile) 일반 발견 캡처를 추가함. 셀 입력
      -> Esc -> Save All -> Close Project -> 재열람
      유지와 Output persist capture 줄의 vendor Write
      성공(바이트/파일명)을 재확인할 것)
- [ ] **양쪽 비트수 IDE 빌드 + 런처 선택** (2026-12-14:
      VS2026에서 MuseVB.IDE를 빌드하면 ide\win-x86 + ide\win-x64
      IDE와 MuseVB.Launcher.exe가 함께 만들어진다. 32비트 OCX
      프로젝트(F1Book/TTF16, fpSpread)를 런처로 열면 win-x86
      IDE가 바로 열리고(publish 대기 없음), 기존 컨트롤이
      placeholder가 아닌 실제 모습으로 표시되며 참조에
      "(missing)"이 붙지 않는지 확인. 일반 프로젝트는 win-x64
      IDE로 열리는지, x64 IDE에서 32비트 OCX 프로젝트를 열면
      옆 폴더 win-x86 IDE로 자동 전환되는지(묻지 않음,
      publish 없음) 확인)
- [ ] **기본값 감사** (2026-12-14: 지적 전에 알아서 — 런처
      인자 없이 실행하면 32비트 IDE가 먼저 열리고 제목에
      (32비트) 표시, 32비트 런타임이 없으면 64비트 IDE로
      대신 열림; VS2026 F5 기본 32비트 IDE; IDE 첫 실행
      최대화 + 창 위치/크기 기억; .vbp 드래그-드롭으로 열기;
      Open 대화상자가 최근 프로젝트 폴더에서 시작; 참조
      대화상자는 COM/OCX 탭이 먼저 열리고 검색란에 포커스,
      OCX 찾아보기는 SysWOW64(32비트 IDE)에서 시작; 없는
      최근 프로젝트는 목록에서 제거; 생성 C# 컴파일 오류는
      20개까지만 표시되고 생성 파일은 obj/에 남음)
- [ ] **OCX 컨테이너 계약** (2026-12-14: 계약 전체 점검 —
      `OCX-CONTAINER-CONTRACT.md`). x86 IDE에서 fpSpread 폼을
      열면 실제 Spread가 표시되고(UserMode=False ambient),
      속성 페이지/자체 디자이너 동사가 열리고, 값을 바꾸고
      닫으면 바뀐 것만 저장되며 문서가 반복 dirty 되지 않는다.
      컨트롤이 스스로 속성을 바꾸면 인스펙터가 갱신되고
      dirty 표시가 된다(IPropertyNotifySink). 만든 exe에서
      OCX 멤버 호출/이벤트(ByRef Cancel 포함)가 동작한다
- [ ] Object Inspector에 타입 라이브러리의 속성(Rows/Cols 등)이
      OCX 카테고리로 뜨고, Rows를 바꾸면 캔버스의 실제 그리드
      행 수가 바뀐다. BackColor는 색상 선택, Font는 폰트
      대화상자로 편집된다
- [ ] Events 탭에 OCX 이벤트(Click/RowColChange 등)가 서명과
      함께 뜨고, 더블클릭하면 그 서명의 핸들러 스텁이 생긴다
- [ ] 코드에서 `grid.TextMatrix(0, 0) = "이름"`,
      `grid.AddItem "Alpha"`를 쓰고 Make → exe가 win-x86으로
      만들어지고(빌드 출력에 win-x86 명시) 실행하면 실제
      컨트롤이 동작한다. Click/RowColChange 핸들러가 불리고,
      ByRef Cancel 이벤트에서 Cancel=True가 편집을 막는다
- [ ] 폼을 저장했다 다시 열면 OCX 속성값이 유지된다(.frm 왕복)
- [ ] VB6에서 만든 .frm+.frx(OleObjectBlob 있음)를 열면 디자인
      타임 속성 상태가 실제 컨트롤에 로드된다. 특히 F1Book
      시트에 엑셀 폼이 로드되어 보이는 VB6 프로젝트를 win-x86
      IDE로 열면 그 모습 그대로 표시되고(빈 시트 아님),
      저장 후 다시 열어도 유지되는지 확인 (2026-12-14 수용
      기준: VB6 .frx 길이 접두사를 벗긴 payload를
      IPersistStreamInit에 로드하도록 수정)
- [ ] 64비트 IDE로 같은 프로젝트를 열면 32비트 OCX는 이유와
      win-x86 안내 배너가 있는 플레이스홀더로 그려지고 IDE가
      죽지 않는다. Make 결과 exe는 그래도 win-x86이다
- [ ] x64 IDE에서 32비트 OCX 프로젝트를 열면 win-x86 IDE로 다시
      열지 묻고, 예를 누르면 같은 프로젝트가 x86 IDE에서 열린다
      (저장 안 한 변경이 있으면 먼저 묻는다). Project 메뉴의
      "32비트 OCX용 x86 IDE로 다시 시작…"으로도 된다
- [ ] 소스 트리에서 재시작을 누르면 진행 대화상자가 즉시 뜨고
      publish 로그가 실시간으로 흐른다(무반응 아님). 취소하면
      publish가 멈추고 취소 안내가 뜬다. 성공하면
      `%LOCALAPPDATA%\MuseVB\ide-cache\win-x86`에 캐시되어
      두 번째 클릭은 publish 없이 바로 x86 IDE가 열린다
- [ ] 32비트 .NET 10 Desktop Runtime이 없으면 publish 전에
      설치 안내(다운로드 주소 포함)가 뜬다. publish가 실패하면
      (예: NuGet 차단) dotnet 오류 꼬리가 대화상자에 그대로
      보이고 전체 로그는 Output 패널에 남는다
- [ ] OCX 등록을 해제하고 실행하면 CLSID와 regsvr32 안내가 든
      명확한 오류가 난다(조용한 빈 화면 아님). 디자이너에서는
      이유 적힌 플레이스홀더가 뜨고 죽지 않는다
- [ ] 참조 파일이 없거나 타입 라이브러리를 읽을 수 없으면
      플레이스홀더+빌드 경고로 떨어진다(조용히 넘어가지 않음)
- [ ] (64비트 OCX가 있으면) 64비트 OCX 프로젝트는 win-x64 exe가
      되고 64비트 IDE에서 실제 컨트롤이 그려진다. 32+64 혼합
      프로젝트는 명확한 컴파일 오류로 멈춘다
- [ ] publish 배포 형태(single-file/self-contained)도 win-x86으로
      퍼블리시되어 OCX 프로젝트가 동작한다. 특히 32비트 OCX
      (F1Book/TTF16) self-contained-single-file exe가
      "현재 PC에서는 이 앱을 실행할수 없습니다" 없이 실행된다
      (2026-12-14 회귀: 번들 뒤 .rsrc 섹션 append가 원인,
      아이콘은 ApplicationIcon으로 publish 시점에 스탬핑).
      framework Make에서
      win-x86 apphost 팩이 없으면 안내 오류가 뜨고,
      `dotnet publish -r win-x86` 한 번 뒤에는 된다
- [ ] 디자이너에서 실제 OCX 표면을 클릭해 선택/이동/크기 조절이
      된다(OCX 자식 창이 마우스를 먹는 컨트롤이면 선택 프레임
      그립/인스펙터 선택기로 선택되는지 확인)
- [ ] VB6 프로젝트(Reference=/Object= 줄 있음)를 열면 References
      노드에 그대로 보이고, 저장해도 줄이 사라지지 않는다
- [ ] Current 탭에서 참조를 제거하고 OK하면 도구상자 Custom
      항목도 함께 사라진다 (Cancel하면 그대로 남는다)

## 소스 코드 버전 관리 (Git)

- [ ] 저장소가 아닌 프로젝트: Source Control ▸ Initialize
      Repository → `.gitignore`(bin/obj 제외)가 생기고 상태
      표시줄에 브랜치가 뜬다
- [ ] 파일 수정 후 탐색기에 `[M]`/`[?]` 마커와 상태 표시줄
      변경 수가 뜬다
- [ ] Commit… → 변경 목록+메시지 입력 → 커밋되고 상태가 clean
- [ ] 원격이 있는 저장소에서 Push/Pull 동작 (Pull은
      fast-forward만; 충돌 시 git 출력이 Output에 뜬다)
- [ ] git이 설치되지 않은 PC에서는 설치 안내 메시지가 뜬다

## 샘플 프로젝트 10개

`samples\` 폴더의 각 `.vbp`를 IDE에서 열어 Make하고 실행한다.

- [ ] 01 Calculator — 버튼으로 12+30=42
- [ ] 02 Notepad — 저장/불러오기 왕복
- [ ] 03 TodoList — 추가/삭제/비우기
- [ ] 04 Clock — 타이머로 시각 갱신
- [ ] 05 FileCopy — DotNet 파일 복사
- [ ] 06 JsonReader — JSON 생성/읽기
- [ ] 07 HttpGet — 실제 HTTP GET (네트워크 필요)
- [ ] 08 ArraySort — 정렬 결과 표시
- [ ] 09 ErrorHandling — 오류 번호 표시
- [ ] 10 FormNavigation — 폼 이동/복귀, 메뉴 동작

## 디자이너 단독 실행 (선택)

- [ ] `MuseVB.Designer.exe`로 `.frm` 열기 → 편집 → 저장 →
      파일이 VB6 형식으로 유지되는지
- [ ] 디자이너 Compile(Ctrl+Shift+B)/Run(F5)

## 배포 옵션

프로젝트 속성에서 배포 형태를 바꿔 Make한다. 크기표는
`DEPLOYMENT.md` 참조.

- [ ] framework (기본): exe+dll 6개 파일, 약 333KB (기본 아이콘 포함, 생성 .cs는 obj/에)
- [ ] single-file: exe 하나만, 약 305KB (SDK 필요, .cs도 안 남음)
- [ ] self-contained: 폴더 약 114MB, 런타임 없는 PC에서 실행
- [ ] self-contained-compressed: exe 하나 약 49MB, 런타임 없는
      PC에서 실행, 첫 실행 속도 체감 확인
- [ ] SDK가 없는 상태에서 single-file Make → 이해할 수 있는
      오류 메시지가 나온다

## 프로그램/폼 아이콘

- [ ] 아이콘을 설정하지 않고 Make → 탐색기/작업 표시줄에 MuseVB
      기본 아이콘(파란 둥근 사각형 mVB)이 보인다 (빈/일반 아이콘 아님)
- [ ] 프로젝트 속성 → Icon Browse…로 .ico 선택 → 미리보기
      표시, 프로젝트 폴더에 파일 복사, Make 후 exe 아이콘이
      그 아이콘으로 바뀐다 (탐색기 + 작업 표시줄 + 폼 창)
- [ ] 프로젝트 아이콘 Clear → 다시 기본 아이콘 (또는 시작 폼
      아이콘)으로 돌아간다
- [ ] 폼 선택 → Object Inspector Icon 행 더블클릭 → .ico
      선택 → 디자이너 제목줄 아이콘 변경, 실행 시 그 폼 창만
      다른 아이콘, 다른 폼은 프로그램 아이콘
- [ ] 아이콘 파일을 지우고 Make → 어떤 파일이 없는지 알려주는
      오류가 나오고 잘못된 exe가 만들어지지 않는다
- [ ] 아이콘이 아닌 파일을 고르면 거부 메시지가 나온다
- [ ] MuseVB.IDE.exe 자체 아이콘이 탐색기/작업 표시줄/창 제목줄에
      기본 아이콘으로 보인다
- [ ] single-file/self-contained로 Make한 exe도 같은 아이콘이다

## ADO 데이터베이스 (MS-SQL)

- [ ] samples/11-Database를 열고 Make → bin에
      Microsoft.Data.SqlClient.dll 등 약 30파일이 함께 들어간다
      (DB 없는 프로젝트는 종전 6파일 그대로)
- [ ] MS-SQL Server(pubs DB)에 연결 문자열을 맞춰 Open →
      DataGrid에 authors 행이 뜨고 상태줄에 레코드 수가 보인다
- [ ] AddNew 버튼 → 새 행이 DB에 들어가고 그리드에 반영된다
- [ ] 틀린 서버/비밀번호로 Open → ADO 오류 번호와 설명이
      상태줄에 뜨고 프로그램이 죽지 않는다
- [ ] 통합 인증(SSPI)과 SQL 인증(User ID/Password) 둘 다 연결된다
- [ ] Toolbox Data 그룹: AdoConnection/AdoRecordset/AdoCommand를
      추가하면 폼 아래 컴포넌트 트레이에 표시되고, 선택·이동·
      삭제·이름 변경이 되며 저장 후 다시 열어도 그대로다
- [ ] AdoConnection 선택 → Object Inspector에서 ConnectionString
      빌더 대화상자로 서버/DB/인증 방식을 골라 연결 문자열이
      만들어지고, Provider/ConnectionTimeout/CursorLocation
      편집이 저장·재열기 후에도 유지된다
- [ ] AdoRecordset의 ActiveConnection 콤보에 폼의 AdoConnection만,
      DataGrid/DataGridView의 DataSource 콤보에 AdoRecordset만
      뜨고, 고른 연결이 저장·재열기 후에도 유지된다
- [ ] 디자인 타임 DataSource만 설정한 그리드(DataGrid/
      DataGridView)가 Recordset Open 시 자동으로 행을 표시하고,
      AddNew/Update/Requery 후에도 그리드가 갱신된다
- [ ] Connection1_ConnectComplete / Recordset1_MoveComplete
      핸들러가 Events 탭에서 만들어지고 실행 시 호출된다
- [ ] samples/11-Database 디자이너로 열기: Connection1/
      Recordset1이 트레이에 보이고 속성(Source/CursorType/
      ActiveConnection/DataSource)이 인스펙터에 그대로 뜬다

## 깨끗한 PC 확인

- [ ] .NET 10 Desktop Runtime만 있는 PC에서 IDE 실행
- [ ] 런타임이 없는 PC에서 framework exe 실행 시 안내가 뜨는지
- [ ] 런타임이 없는 PC에서 self-contained exe 실행
- [ ] 배율 150%에서 만든 프로그램 창이 흐리지 않다

## CommonDialog shim (2026-12-14)

- [ ] `samples/12-CommonDialog`를 IDE에서 열어 Make → win-x64로
      빌드되고, Open/Color/Font/Print 대화상자가 뜬다.
- [ ] CancelError=True에서 취소 → 오류 32755 경로(상태 표시
      "cancelled")로 간다.
- [ ] Toolbox Dialogs 그룹의 CommonDialog를 폼에 놓으면 트레이에
      들어가고, 속성창 행이 보이며, 저장 후 다시 열어도 같다.

## 하이브리드 H1 (2026-12-14)

- [ ] `samples/13-Hybrid`를 IDE에서 열어 Make/F5 → Run 클릭 시
      상태 라벨에 `total=185 (2 people)`가 뜬다.
- [ ] 코드 편집기에서 `Imports`/`Of`/`LongLong`/`Decimal`이
      키워드로 강조되고, 프로시저 드롭다운/스캐너가 깨지지 않는다.
- [ ] 기존 VB6 프로젝트를 수정 없이 열어 Make가 그대로 된다
      (하이브리드 문법을 쓰지 않는 파일 의미 무변경).

## 설치 패키지 (setup, 2026-12-14)

- [ ] F1Book 프로젝트 Build > Make Setup Package… → setup 폴더에
      install.bat/manifest.json/payload(TTF16.ocx 포함)가 생긴다
- [ ] OCX가 등록 안 된 PC에서 install.bat 실행 → 관리자 권한
      상승, Program Files (x86)에 설치, TTF16.ocx가
      SysWOW64 regsvr32로 등록되고 exe가 실행된다
- [ ] .NET 10 Desktop Runtime(32비트)이 없는 PC에서는 설치가
      다운로드 안내와 함께 중단된다
- [ ] 바탕화면/시작 메뉴 바로가기가 생기고, 설정 > 앱에서
      제거하면 OCX 등록 해제 + 폴더/바로가기 삭제가 된다

## ERP 관용구 감사 Phase6 (2026-12-14)

- [ ] Declare 실제 호출: kernel32 GetTickCount, user32 MessageBoxA
      (Alias), GetPrivateProfileStringA ByRef String 버퍼가 Windows에서
      실제로 동작한다 (헤드리스에서는 컴파일만 검증).
- [ ] SendKeys/AppActivate/Clipboard가 실제 Windows 동작과 맞는지
      (현재 무동작/인프로세스 저장소 — 필요하면 WinForms 쪽 구현).
- [ ] SaveSetting/GetSetting 레지스트리 영속이 필요한 프로젝트인지
      (현재 인프로세스만).
- [ ] VB6가 쓴 CP949 Binary/Random 파일을 읽어야 하는 프로젝트인지
      (현재 문자열 UTF-8).

## Close Project + 가방 영속 (2026-12-15)
- [ ] File > Close Project: 저장 안 한 변경 확인 후 빈 IDE로 돌아가고(IDE 종료 아님), 최근 프로젝트로 다시 열린다.
- [ ] F1Book 내부 편집 셀 입력 → Esc(예외 없음) → Save All → Close Project → 다시 열기: 입력이 그대로 보인다 (Output persist capture는 property bag 전용, OcxState/Save 호출 없음).

## fpSpr60 식별자 + Save 캡처 (2026-12-15)
- [ ] fpSpr60 프로젝트 Make Setup Package: 생성 C# CS1001/CS1055 연쇄 오류 없이 컴파일된다.
- [ ] OCX 내부 편집 셀 입력 → (Esc 없이) Save All → Close Project → 다시 열기: 입력 유지. Esc 후 Save All 경로도 동일.
- [ ] Output에 persist capture (save) 줄, vendor discovery 판정, restore 줄(저장 블롭 지문+벤더 레시피)이 남는다. 유지 안 되면 그 줄들을 그대로 알려줄 것.

## 큐 순서 + setup.exe (2026-12-16)
- [ ] F1Book 셀 입력 → Esc → Save All → Close → 재열람: 입력 유지 (복원이 InitNew 뒤에 적용되는지).
- [ ] Make Setup Package → setup 폴더에 <Name>-Setup.exe 생성 (IExpress 아님, self-contained 부트스트랩), 다른 PC(.NET 없어도)에서 실행하면 권한 상승 후 설치+OCX 등록까지 된다.

## GUI 설치 마법사 (2026-12-16)
- [ ] Make Setup Package → <Name>-Setup.exe 실행 시 도스/콘솔 창 없이 설치 마법사(시작 → 설치 위치 → 진행 → 완료)가 뜬다. UAC는 처음 한 번만.
- [ ] 설치 위치 변경(찾아보기), 바로가기 체크 해제, 진행 페이지 기록 표시, 완료 후 바로 실행 체크가 동작한다.
- [ ] 설치 중 취소/닫기 확인, 실패 시(예: .NET 런타임 없음) 기록이 남은 채 다시 시도할 수 있다.
- [ ] `/quiet` 실행 시 UI 없이 설치된다. 제거(설정 > 앱) 시 콘솔 창이 뜨지 않는다.

## 설치 프로그램 기본값/안전 점검 (2026-12-16, 로컬 수정·미푸시)
- [ ] 다른 관리자 자격 증명으로 UAC 승격해 설치해도 바로가기가 공용 바탕화면/시작 메뉴(모든 사용자)에 생기고, 제거 시 함께 사라진다. 옛 설치본의 사용자별 바로가기도 정리된다.
- [ ] 기존 파일이 있는 폴더를 설치 위치로 골라 설치→제거하면 설치한 파일만 지워지고 원래 파일과 폴더는 남는다. 기본 위치 설치→제거하면 설치 폴더까지 사라진다(제거 스크립트 자신 포함, 수 초 지연 가능).
- [ ] 설정 > 앱 항목에 크기(EstimatedSize)·설치 날짜가 보이고, 수정/복구 버튼이 없다(NoModify/NoRepair).
- [ ] 앱 실행 중 재설치/제거를 시도하면 복사/삭제 전에 "실행 중입니다" 안내로 중단된다.
- [ ] 완료 페이지 바로 실행 체크박스에 관리자 권한 실행임이 표시된다.

## TTF160 ByRef pFileType 벤더 영속 (2026-12-16)
- [ ] TTF160 F1Book 내부 편집 셀 입력 → Esc → Save All → Close Project → 다시 열기: 입력 유지. Output persist capture 줄에 vendor discovery 거부(Write/Read: rejected ... pFileType ByRef)가 더 이상 없고 vendor Write 성공이 찍힌다.
- [ ] 재열람 시 vendor Read(<file>, 1 (ByRef)) 성공 + ByRef read-back 값이 로그에 남는다. 유지 안 되면 persist capture/restore 줄을 그대로 알려줄 것.

## 벤더 발견 일반화 (2026-12-16, 양쪽 브랜치 푸시됨)
- [ ] 기존 F1Book(TTF16/TTF160)·fpSpread 내부 편집 → Save All → Close Project → 다시 열기: 입력 유지, Output vendor Write/SaveToFile 성공 줄 그대로(일반화 회귀 없음).
- [ ] Write/Read·SaveToFile/LoadFromFile이 아닌 쌍(WriteFile/ReadFile, SaveData/LoadData, SaveState/LoadState·RestoreState, SaveGrid/LoadGrid 등)을 가진 OCX가 있으면 내부 편집 → Save All → Close → 재열람 유지. Output persist capture 줄에 vendor 후보 쌍과 성공 줄이 찍힌다.
- [ ] 파일명 파라미터가 Variant이거나 문자열 파라미터가 하나뿐인 OCX, 반환값이 String인 OCX, 같은 이름 오버로드가 여럿인 OCX, Optional 개체/배열/ParamArray 파라미터가 있는 OCX에서 vendor discovery 거부 줄 없이 캡처·복원이 된다. 거부되면 그 줄을 그대로 알려줄 것.
- [ ] 맨 Save/Load 쌍만 있는 OCX는 의도적으로 벤더 캡처를 하지 않는다(부분 저장이 property bag을 선점할 위험). 그런 OCX에서 내부 편집이 유지되지 않으면 Output의 vendor discovery 줄(Save/Load 이름 포함)을 알려줄 것 — 근거를 보고 쌍 추가를 판단한다.

## F1Book FileType/확장자 + 라이브 재로드 (2026-12-16, 양쪽 브랜치 푸시됨)
- [ ] F1Book sheet1 셀 입력 → sheet2 셀 입력 → Esc: sheet2 입력이 그대로 있고 sheet1 1,1에 sheet2 내용이 들어가지 않는다. Save All → Close Project → 다시 열기에서도 두 시트 모두 유지.
- [ ] Output persist capture 줄에 vendor Write(<file.vts>, 1) 또는 Write(<file.xls>, 2)가 파일을 만들고 score 줄과 함께 성공으로 찍힌다(타입 3의 8-22B 텍스트 파일이 채택되지 않는다). 둘 다 파일이 안 생기면 시도별 줄 전체를 알려줄 것.
- [ ] Esc 직후 "live host preserved across rebuild ... captured from this live host, no blob reload" 줄이 찍히고 restore 줄이 따라오지 않는다.

## 벤더 캡처 사전 점검 후속 (2026-12-16, 로컬 수정·미푸시)
- [ ] F1Book sheet1+sheet2 편집 → Esc: Output에 vendor Write(<file.vts>, 1) 성공 + score 줄 한 번으로 끝나고, Write(<file.xls>, 2)/타입 3~12 시도 줄이 따라오지 않는다(네이티브 .vts가 strong으로 조기 종료). .vts가 안 생기면 .xls 성공에서 멈추는지 확인.
- [ ] Esc 후 Save All을 두 번 눌러도 두 번째에는 save capture 시작 줄이 찍히지 않는다(동일 캡처는 pending 해제). 찍히면 그 줄 전체를 알려줄 것.
- [ ] sheet2 편집 → Esc → Undo → Redo: 시트 내용이 undo/redo를 그대로 따라오고, redo 후 sheet2 입력이 보인다(지문 만료 확인).
- [ ] sheet2에서 편집하고 Esc로 빠져나온 직후 활성 시트가 sheet1으로 되돌아가지 않는다(낡은 Sheet 스칼라 재적용 차단).
- [ ] 재열람 시 vendor Read 줄의 ByRef read-back이 요청 타입과 같고, 다르면 "format was auto-detected/coerced" 경고 줄이 찍힌다. 경고가 찍히면 두 시트 유지 여부와 함께 알려줄 것.

## 벤더 Write 타입 5 사망 수정 (2026-12-16, 로컬 수정·미푸시)
- [ ] F1Book sheet2 편집 → Esc: IDE가 죽지 않는다. Output 시도 줄은 최대 1/.vts, 2/.xls, 3/.txt, 4/.txt까지만이고 타입 5 이상 줄이 없다. 파일이 생긴 시도에서 바로 멈춘다.
- [ ] F1Book 내부 편집 종료: vendor Write 시도가 타입라이브러리 이름 워크북 상수 하나로만 찍히고(추측 1~4 연속 시도 없음), 파일이 안 생기면 property bag 폴백 로그로 끝나며 IDE가 죽지 않는다.
- [ ] F1Book 내부 편집 진입 → 변경 없이 Esc/바깥 클릭: IDE가 먹통이 되지 않는다. Output에 vendor Write(<file.vts>, 5) 시도가 없고, 이름에 exact VTS/XLS/XLSX 토큰이 있는 상수가 없으면 vendor discovery 거부 진단(exact VTS/XLS/XLSX token) 뒤 property bag 폴백으로 끝난다. exact-token 상수가 있으면 그 값 하나로만 Write가 찍힌다.
- [ ] F1Book 내부 편집 → Esc: IDE가 죽지 않고 Output persist capture 줄에 "isolated Save helper" 결과가 찍힌다(성공 시 stream blob fingerprint, 실패 시 crashed/timed out/refused/blocked 이유). Save All → Close Project → 다시 열기에서 sheet1/sheet2 입력이 유지되고, 재열람 restore 줄이 vendor Read가 아닌 stream blob 경로인지 확인. 헬퍼가 죽은 경우 두 번째 Esc에서는 blocked 줄이 찍히고 30초 대기가 반복되지 않는지 확인.
- [ ] F1Book 내부 편집 셀 입력 → Esc → Save All → Close Project → 다시 열기: 입력이 유지되고 Output에 "sheet-cell capture" / "sheet-cell restore" 줄이 찍힌다(벤더 거부 + bag 없음 상태에서 셀 디스패치 캡처가 운반). 변경 없이 Esc만 하면 문서가 dirty해지지 않는지, sheet2 입력도 유지되는지 확인.
- [ ] F1Book sheet1/sheet2에 각각 다른 내용 입력 → Save All → Close Project → 다시 열기: 시트 순서·이름·내용이 뒤바뀌지 않고, 시트 이름 다이얼로그가 뜨지 않는다. Output 캡처 줄에 시트 이름 목록이 찍히는지 확인.
- [ ] VB6으로 작성된 F1Book 원본 프로젝트 열기: OCX가 저장된 시트 상태로 열리고(초기화 아님), Output에 "OcxState-before-create: slice/declared/payload" 줄이 찍힌다.

## VB6 property-bag 로드 (2026-12-17, 로컬 수정·미푸시)
- [ ] 달력 프로젝트(2021-01-29_vb6_calendar_test_03) 열기: IDE가 힙 손상(0xc0000374)으로 종료되지 않고, F1Book 4개와 fpSpread 2개 양식이 그대로 보이며, Output에 컨트롤마다 "IPersistPropertyBag.Load -> HRESULT 0x00000000; served N read(s): ..." 줄이 찍힌다. "has no member '_0'" 줄이 없다. SpreadDesigner는 served이거나 missed reads에 요청 vt와 함께 찍힌다(객체 재구성 실패 시 type mismatch로 안전하게 거부). missed reads가 찍히면 그 이름 목록을, 종료되면 ocx-breadcrumb.log 마지막 IPropertyBag.Read 줄을 알려줄 것.
