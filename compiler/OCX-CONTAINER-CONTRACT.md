# OCX 컨테이너 계약 체크리스트 (2026-12-14)

VB6/VS/SharpDevelop가 OCX마다 따로 대응하지 않는 이유는 컨테이너
계약(ActiveX container contract)을 한 번 완성해 두기 때문이다.
이 문서는 그 계약 전체와 MuseVB의 상태를 기록한다. 개별 OCX 오류는
이 표의 어느 조각이 빠졌는가로 진단한다.

상태: ✅ 구현+헤드리스 검사 / 🟡 구현, Windows 실기 확인 필요 /
⚠️ 부분 구현·문서화된 한계

| # | 계약 항목 | 이전 | 이후 | 구현 위치 |
|---|---|---|---|---|
| 1 | 활성화/라이선스: AxHost, IClassFactory2 라이선스 키, CLSID 해석, 비트수, 레지스트리 뷰 | ✅ | ✅ | `VbAxHost`, `AxActivation`, `AxHosting` |
| 2 | 호출: AxImp 호환 조기 바인딩 인터롭 생성 (DispId, MarshalAs BStr/SafeArray/Currency/Date/Variant, ByRef, optional) | ❌ 늦은 바인딩+수동 마샬링만 | 🟡 인터롭 인터페이스 생성+컴파일 검사, facade는 늦은 바인딩 폴백 유지 | `InteropGenerator` (신규), `TypeLibModel.DefaultInterfaceId` |
| 3 | 영속성: 상태 블롭 우선 (IPersistStreamInit/Stream/PropertyBag → .frx OleObjectBlob), .frm 스칼라는 스냅샷 diff만 | 🟡 과잉 동기화 버그 수정됨 | ✅ 블롭 우선 + diff 스칼라, 대량 동기화 없음 | `OcxPropertySync`, `DesignCanvas.SyncOcxFromLive` |
| 4 | Extender 속성: Left/Top/Width/Height/Visible/Enabled/TabIndex/TabStop/Tag/Name/Index/Container/Parent/ToolTipText/HelpContextID/DragMode/DragIcon/Dock/Anchor | ✅ | ✅ | `AxExtender` 단일 라우팅 표 |
| 5 | Ambient 속성: UserMode/LocaleId/DisplayName/BackColor/ForeColor/Font/SupportsMnemonics/MessageReflect | 🟡 dispid 표 오류, UserMode 디자이너에서 True, Font/Mnemonics/MessageReflect 없음 | 🟡 표 정정(-701…-732), design site 설치로 UserMode=False, Font/부모 동기화, LocaleId 기본=현재 문화 | `VbAxHost.VbAxSiteContract`, `DesignCanvas` |
| 6 | 동사/속성 페이지: EnumVerbs/DoVerb(실제 client site), ISpecifyPropertyPages, 디자인 중 이벤트 freeze | 🟡 동사 사이트 null, -7 동사 누락 | 🟡 실제 사이트+rect, -7 자체 디자이너 우선, freeze ref-count 스코프 | `VbAxHost.ExecuteOcxVerb`, `OcxVerbs` |
| 7 | Site 인터페이스: IOleClientSite/IOleInPlaceSite/IOleControlSite/ISimpleFrameSite (AxHost 내부), IPropertyNotifySink, IAdviseSink | ❌ notify advise 없음, 이벤트 sink가 notify 포인트까지 advise | 🟡 전용 notify sink(OnChanged→dirty+인스펙터, OnRequestEdit 허용), IAdviseSink, 포인트 분리 | `VbAxHost`, `DesignerSession.ClassifyOcxNotify` |
| 8 | 이벤트: connection point, 전 source 인터페이스, ByRef Cancel | ✅ | ✅ notify 포인트 제외로 안전화 | `VbAxHost.AxEventSink` |
| 9 | 디자인 타임: 마우스+커서 소유(기하학적 영역, WM_SETCURSOR 포함), 선택/이동, 드래그/크기 조절, 우클릭 메뉴, 클립보드, 잠금. 내부 조작은 런타임 전용, 내부 디자이너는 동사/속성 페이지로만 진입 | 🟡 HWND 부모 관계만으로 소유자 판정, WM_SETCURSOR 미가로채기 → OCX마다 십자 커서/드래그 상이 | 🟡 영역 전체 디자이너 소유, 이동 십자 통일(선택 여부 무관), 헤드리스 행렬 검사 | `DesignCanvas`, `CanvasMouseRouting` |
| 10 | 오류 격리: OCX 실패가 IDE를 죽이거나 조용히 플레이스홀더로 교체하지 않음, 구체 진단 | ✅ | ✅ notify/ambient 실패도 진단만 | `OcxDiagnostic`, `AxHosting.Decide` |

## 호출 방식 (2번) 상세

- 생성 위치: `MuseVB.ActiveX.Generated.<Library>.Interop` 네임스페이스,
  facade와 같은 생성 파일에 함께 emit된다.
- 기본 인터페이스: `[ComImport, Guid(DefaultInterfaceId),
  InterfaceType(InterfaceIsIDispatch)]`, 멤버마다 `[DispId]`.
- 정확한 COM 너비: I2→short, R4→float, UI4→uint(OLE_COLOR),
  BSTR→string/BStr, CY→decimal/Currency, DATE→DateTime,
  VARIANT→object/Struct, SAFEARRAY→타입 배열+SafeArraySubType.
- 인덱스 속성은 get_/set_, putref는 set_<Name>Ref, 쓰기 전용은
  setter만. 이벤트 인터페이스도 같은 형태로 생성(ByRef Cancel 유지).
- optional: 타입 라이브러리 기본값이 상수면 C# 기본값, 아니면
  `[Optional] object` + `Type.Missing`으로 생략.
- IID를 모르면(옛 헬퍼 JSON) 해당 인터페이스를 건너뛰고 주석을
  남긴다. Guid.Empty를 emit하지 않는다.
- facade의 늦은 바인딩 경로는 폴백으로 유지한다. 조기 바인딩
  인터페이스로의 전면 전환은 Windows에서 실제 OCX 캐스트/이벤트
  sink가 확인된 뒤 단계적으로 한다.

## 남은 진짜 한계

- COM 실동작(활성화, advise, freeze, 조기 바인딩 캐스트)은
  Linux에서 실행 불가 — Windows + 실제 OCX 확인 필요.
- Ambient 답변 자체는 AxHost 소유라 override 불가.
  SupportsMnemonics는 QuickActivate 플래그로만 주장된다.
- unknown/hidden dispid 변경은 dirty 표시만 되고 모델로 읽어오지
  못한다(다음 dialog 블롭 동기화가 캡처).
- OCX 레코드(UDT) VT_RECORD 마샬링 미지원, open generic 컨트롤
  배치 불가, 비트수(32비트 OCX는 win-x86 IDE/exe).
- facade 속성이 같은 라이브러리 helper coclass 타입이면 코드가
  그 coclass도 참조해야 wrapper가 emit된다.


## 2026-12-14 vaSpread 후속

- 타입 라이브러리가 getter를 선언했지만 0x80020009로 거부하는
  셀-컨텍스트 속성은 관찰 기반 쓰기 전용으로 기억해 재읽기/
  로그 반복을 없앴다(요약 한 줄).
- `IPersistPropertyBag` 선언에 `IPersist.GetClassID` 슬롯이
  빠져 있어 Save가 Load 슬롯을 호출하던 vtable 버그 수정 —
  속성 가방 폴백이 실제로 동작한다. 블롭 저장은
  clear-dirty 형태로 한 번 재시도한다.
- 남은 한계: 스트림·가방 저장을 둘 다 거부하는 컨트롤의
  쓰기 전용 셀 속성은 디자이너 내부 변경이 유지되지 않는다
  (코드 설정은 런타임 정상). Windows 재확인 필요.

## 2026-12-15 ComImport 평탄화

- MSACAL.Calendar 내부 편집 진입 AccessViolation
  (0x80004003)이 캡처 순서 수정 후에도 같은 자리
  (`IPersistStream.Save`)에서 재발해 근본 원인을 확정했다:
  .NET `[ComImport]`는 관리 인터페이스 상속을 vtable에
  반영하지 않으므로 `IPersistStream : IPersist` 선언에서
  `Save` 호출이 실제로는 네이티브 `Load(빈 스트림)` 슬롯을,
  `IsDirty`가 `GetClassID` 슬롯을 호출하고 있었다.
  fpSpread 스트림 Save의 E_FAIL도 같은 결함이었다.
- 같은 결함이 있던 IPersistStream, IPersistStreamInit,
  IPersistStorage, IPersistFile, IPersistPropertyBag,
  IPicture(: IDispatch) 6개를 전부 평탄화했다(상속 제거,
  베이스 메서드 재선언). 나머지 COM 선언은 이미 평탄화
  상태임을 전수 확인했다.
- 재발 방지: ComImport 인터페이스에 관리 베이스가 있으면
  IdeCheck가 실패한다(IdeCheck 104/104, 적합성 320/320).
- 위 vaSpread 후속의 "스트림·가방 둘 다 거부" 한계와
  영속성 폴백 체인의 실제 동작은 이 수정으로 전제가
  바뀌었으므로, Windows에서 MSACAL 내부 편집 진입,
  fpSpread/F1Book 내부 편집 입력 → 종료 → 재진입/저장·
  재열람으로 재확인해야 한다. 헤드리스 검사만으로는
  확정하지 않는다.
- 후속(2026-12-15): 평탄화 푸시 후에도 F1Book 내부 편집
  진입에서 ExecutionEngineException(0x80131506)이
  재발했고 브레드크럼 마지막 줄은
  `IPicture.SaveAsFile('MouseIcon')`였다. IPicture 선언
  자체는 올바르고(평탄화된 IDispatch 4슬롯 뒤 olectl.h
  순서, IdeCheck vtable 핀), 원인은 설정 안 된 MouseIcon이
  반환하는 빈 StdPicture(PICTYPE_NONE, 핸들 0)에 대한
  SaveAsFile fault로 판단했다. `GetOcxPictureBytes`가
  SaveAsFile 전에 GetType/GetHandle(둘 다 브레드크럼 기록)로
  빈 그림을 건너뛰고, AccessViolation 시 그 호스트의 그림
  캡처를 영구 비활성화한다. Windows 재확인 대기 —
  그래도 fault하면 브레드크럼 마지막 줄
  (GetType/GetHandle/SaveAsFile 중 어디인지)이 단서다.

- 후속 2(2026-12-15): 빈 그림 가드 후에도 같은
  ExecutionEngineException이 `IPersistStreamInit.Save`
  호출 줄에서 재발했다. 같은 인터페이스의 IsDirty는
  정상 반환해 vtable 슬롯은 맞았으므로, 스트림 Save를
  AxHost `GetOcxState`와 같은 원시 포인터 경로로
  바꿨다: `Marshal.GetIUnknownForObject` +
  QueryInterface로 persist 포인터를 얻고, 원시
  `CreateStreamOnHGlobal` 스트림에 ole32
  `OleSaveToStream`을 호출한다(RCW 캐스트, Interface
  마샬링, BOOL 마샬링이 경로에서 제거됨).
  OleSaveToStream이 앞에 쓴 CLSID 16바이트는 컨트롤
  CLSID와 일치할 때 제거해 기존 블롭 형식(Save
  데이터만)을 유지하고, clearDirty는 항상 TRUE다.
  브레드크럼 `OleSaveToStream(persist, stream)`와
  persist 로그의 두 포인터·HRESULT가 진단 단서다.
  양쪽 브랜치 푸시 완료, Windows 재확인 대기.

- 후속 3(2026-12-15): `OleSaveToStream` 줄에서도 같은
  ExecutionEngineException이 재발했다. 컨트롤 Save
  자체가 UI 활성화 상태에서 fault하는 것으로 보고
  캡처 시점을 옮겼다. 진입/속성 페이지·verb 스냅샷은
  스칼라만(`BlobSkipped`, 활성화 전에 촬영, Save 호출
  없음), 종료/닫힘 동기화는 `DeactivateOcxUi`
  (UIDeactivate + UIDead=True) 후에만
  블롭을 캡처해 저장된 .frx 블롭과 diff한다(다르면
  기록, 같으면 무변경·무dirty). verb/디자이너 창이
  스스로 UI 활성화한 경우도 닫힘 캡처 전에 무조건
  UIDeactivate한다. 라이브 호스트 보존(지문 검사)이
  캡처 실패 시에도 세션 내 입력을 옛 블롭으로 덮지
  않는다. Windows 재확인 대기: F1Book 내부 편집 진입
  예외 없음, 셀 입력 → 종료 → 재진입/저장·재열람 유지,
  무편집 진입·종료 시 dirty 없음.

- 후속 4(2026-12-15): 내부 편집 진입은 됐지만 스크롤바만
  움직이고 셀 이동/입력/시트 탭이 안 됐으며, Esc 종료
  캡처(OleSaveToStream)에서도 같은
  ExecutionEngineException이 재발했다. ambient
  UserMode=False가 셀 입력을 막는 것으로 보고, 내부 편집
  동안만 UserMode=True로 뒤집는다(활성화 전 -709 통지,
  design site DesignMode 토글 — 사이트 제거 없음). 종료는
  UIDeactivate → 캡처(UserMode=True 유지) → UserMode=False
  복원 순서다. 캡처는 IPersistPropertyBag 우선: 완전한
  가방(버려진 개체 값 없음)이 있으면 스트림 Save를
  호출하지 않는다(uncatchable native fault 회피). 가방이
  없거나 불완전하면 기존 storage/stream/file 체인이다.
  Windows 재확인 대기: 셀 이동/입력/시트 탭, Esc 종료
  예외 없음, 입력 유지.

- 후속 5(2026-12-15): 셀 이동/입력은 됐지만, 가방이
  불완전해 스트림 체인으로 폴백한 Esc 종료
  OleSaveToStream에서 같은 ExecutionEngineException이
  재발했다. 디자이너 종료/닫힘 캡처에서 인프로세스
  IPersistStream/IPersistStorage/IPersistFile Save를
  완전히 제거했다(`CaptureLiveOcxBlob`은
  `SaveOcxBlob`을 호출하지 않는다; 정책은 순수 함수
  `OcxPropertySync.DecideExitCapture`로 고정, DesignerCheck
  검증). 캡처는 property bag 전용: 대표 가능한 항목이
  하나라도 있으면 불완전한 가방도 저장하고 버려진 개체
  값 이름을 로그에 남긴다. 가방이 없거나 전부 버려지면
  블롭 캡처를 건너뛰고 저장된 .frx 블롭을 건드리지
  않으며, 스칼라 동기화와 라이브 호스트 보존이 세션 내
  입력을 지킨다. 대가(명시): 스트림 블롭만 담는 상태는
  저장·재열람 후 남지 않을 수 있다 — 라이브 컨트롤
  상태를 헬퍼 프로세스로 옮길 수 없고, Save를 찔러보는
  것 자체가 IDE를 죽이므로 수용한다. `SaveOcxBlob`
  자체는 런타임/호스트 호출용으로 남는다. Windows
  재확인 대기: Esc 종료 예외 없음, 셀 입력이
  종료·재진입(세션 내)과 저장·재열람(가방 범위) 후
  유지되는지, Output persist capture 줄에 버려진
  항목 이름이 찍히는지.

- 후속 6(2026-12-15): 다른 개발툴(VS/VB6) 분석 결과,
  핵심 차이는 사이트 인터페이스(AxHost OleInterfaces를
  그대로 씀)가 아니라 생성 순서였다. VS는
  BeginInit -> OcxState 설정 -> EndInit으로 AxHost가
  InitNew 대신 IPersistStreamInit.Load로 depersist하게
  한다. 우리는 생성(InitNew) 후 Load를 겹쳤다.
  LoadOcxBlob은 생성 전이면 AxHost.OcxState로 넘긴다.
  File > Close Project 메뉴도 추가했다.
- 후속 7(2026-12-15): 종료 캡처의 AxHost.OcxState
  getter도 F1Book에서 ExecutionEngineException으로
  fault했다(모든 인프로세스 Save 형태가 fault). 종료
  캡처는 다시 property bag 전용이며, 가방 개체 값은
  그림->바이트, 중첩 IPersistPropertyBag->중첩 가방으로
  변환해 저장·재열람/코드생성에서 재적용한다. Close
  Project가 IDE를 종료시키던 것은 OCX 호스트 Dispose
  (OLE teardown) 경로로 보고, 캔버스 종료 시 호스트를
  Dispose하지 않고 분리해 살려둔다. Windows 재확인
  대기: 셀 입력 -> Esc 예외 없음 -> Save All ->
  Close Project(빈 IDE) -> 재열람 유지.
- 후속 8(2026-12-15): 재확인 결과 Esc/Close는 됐지만
  내부 편집 수정이 Save All -> 닫기 -> 재열람에서
  초기화됐다. 가방은 셀 데이터를 담지 않고 인프로세스
  Save는 전부 fault하므로, 컨트롤 자신의 문서 저장
  dispatch 메서드를 쓴다: 타입라이브러리에서
  Write/Read(F1Book), SaveToFile/LoadFromFile(fpSpread)
  같은 정확 이름 쌍을 일반 발견(VendorStateDiscovery)
  해 임시 파일로 캡처하고, 바이트+복원 레시피(로드
  메서드/파일명/인자 시도)를 .frx OleObjectBlob에
  'V' 태그로 저장한다. 종료 캡처는 벤더 우선, 실패/
  후보 없음이면 property bag 폴백. 복원은 디자이너
  재열람과 생성 코드 모두 LoadOcxBlob이 로드 메서드를
  호출한다. 모든 시도가 Output persist: 로그에 남는다.
  Windows 재확인 대기: 셀 입력 -> Esc -> Save All ->
  Close Project -> 재열람 유지, persist capture 줄에
  vendor Write 성공이 찍히는지.
- 후속 9(2026-12-15): 재확인 결과 내부 편집 수정이
  여전히 초기화됐고, fpSpr60 setup 컴파일은 생성 C#
  CS1001/CS1055 연쇄 오류(1428개)로 죽었다. (1) 식별자:
  SanitizeIdentifier의 @키워드에 접두/접미를 붙이는
  형태(get_@event, @eventEventHandler, Ax@class)와
  파라미터 소문자화로 생기는 키워드(Event->event),
  위생 후 충돌(Foo-Bar/Foo_Bar), 중복 파라미터,
  void 슬롯이 전부 무효 C#였다. RawIdentifier로 만들고
  최종 철자에서 한 번만 EscapeIdentifier 하도록
  파사드/인터롭 전체를 고치고, 이상한 이름 픽스처가
  Roslyn으로 컴파일되는 검사를 추가했다(WinFormsCheck
  47/47). (2) 영속성: 캡처가 Esc 종료 때만 돌던 것을
  Save All/빌드/닫기 확인(FlushForSave)에서도 돌게
  했다 — 내부 편집 중이면 종료시켜 캡처하고, 종료
  캡처가 저장 블롭 변경을 증명 못 했거나 live-dirty인
  컨트롤은 blob-only로 재캡처한다(스칼라 기본값
  대량 동기화 없음, DesignerCheck 83/83). 벤더 발견
  판정(반쪽 쌍/시그니처 거부 사유), 저장 캡처, 복원
  (저장 블롭 지문+벤더 레시피)이 Output에 남는다.
  Windows 재확인 대기: fpSpr60 setup 컴파일, 셀 입력
  -> Save All(편집 중/Esc 후 모두) -> Close -> 재열람
  유지, persist capture (save) 줄과 restore 줄.

- 후속 10(2026-12-16): AxHost 레퍼런스 대조에서 결정적
  순서 차이를 찾았다. AxHost 생성은 GetOcxCreate ->
  AttachInterfaces -> QuickActivate/SlowActivate ->
  DepersistControl(InitNew/Load) 순인데, 우리
  AttachInterfaces가 큐(벤더 Read 복원 + 스칼라)를
  Depersist 전에 flush해서 InitNew가 복원 상태를
  초기화했다. 큐 flush를 Depersist 이후
  (OnHandleCreated/EnsureOcx의 EndInit 이후)로 옮겼다
  (_queueReady). Save fault도 이 비정상 순서의
  후유증일 가능성이 크나, 인프로세스 Save 재도입은
  Windows에서 이 순서로 먼저 확인한 뒤 판단한다.
  setup은 폴더형에 더해 단일 <Name>-Setup.exe를
  생성한다. IExpress는 사용자 PC에서 SED 오류가 나
  폐기했고, C# 부트스트랩에 패키지 zip을 내장해
  self-contained single-file로 publish한다
  (권한 상승 -> 임시 폴더 추출 -> install.ps1).

- 후속 11(2026-12-16): 다른 F1Book(TTF160)에서는 벤더
  발견이 Write/Read를 거부했다 — Read의 pFileType가
  ByRef Integer(VB6 기본값)인데 발견이 ByRef를 전부
  거부했기 때문이다. ByRef 스칼라(문자열/숫자/불리언
  등)는 시도 값으로 채우고 VT_BYREF|VARTYPE 힌트로
  호출한 뒤 값을 읽어 로그에 남긴다(ByRef 배열/개체는
  계속 거부). 복원 레시피의 ByRef 표시는 .frx 블롭
  VtHint 필드에 VT_BYREF 비트로 실려 왕복한다(옛 블롭은
  비트가 꺼져 있어 그대로 읽힌다). 함께 VARIANT ByRef
  마샬링을 바로잡았다: VT_BYREF|VT_I2는 short를 가리켜야
  하는데 기존에는 VARIANT 구조체를 가리켜 컨트롤이 내부
  vt 값(2)을 파라미터 값으로 읽었다. 이벤트 싱크의
  ByRef 쓰기(Cancel 등)도 같은 형식으로 맞췄다.
  Windows 재확인 대기: TTF160 셀 입력 -> Esc/Save All
  -> Close -> 재열람 유지, Output에 vendor Write 성공과
  Read의 ByRef read-back 줄.

- 후속 12(2026-12-16, 양쪽 브랜치 푸시됨): "개별 OCX마다
  이런 문제가 발생하면 안되는데"에 따라 벤더 발견의
  우연한 거부/오선택 패턴을 한 번에 일반화했다
  (VendorStateDiscovery). 파일명 파라미터는 file/path
  이름이 앞선 SheetName류(name만 포함)보다 우선하고
  ("Profile"의 file 부분문자열 제외), 문자열 파라미터가
  하나뿐이면 위치·이름과 무관하게 파일명으로 인정하며,
  이름이 file/path/name 계열인 Variant 파일명 파라미터도
  VT_VARIANT 힌트로 인정한다(ByRef Variant는
  VT_BYREF|VT_VARIANT 전체 VARIANT 저장소). String/
  Variant 반환은 무시하고(개체/배열 반환은 계속 거부),
  같은 이름 오버로드는 쓸 수 있는 서명을 찾을 때까지
  모두 검사해 선택한 DispId로 호출한다. Optional
  개체/배열/ParamArray 파라미터는 거부 대신
  Nothing/빈 배열로 채우고 Missing(생략) 대체 시도를
  함께 둔다(필수 개체/배열은 손실 있는 저장이 가방을
  선점할 수 있어 계속 거부). 새 인자 종류
  (Nothing/EmptyArray/Missing)는 기존 .frx 블롭 필드에
  Kind 값만 추가돼 옛 블롭은 그대로 읽힌다. 정확 이름
  쌍에 WriteFile/ReadFile, SaveFile/OpenFile,
  SaveData/LoadData, SaveState/LoadState,
  SaveState/RestoreState, SaveGrid/LoadGrid(vsFlexGrid)를
  기존 쌍 뒤에 추가했다. 맨 Save/Load는 넣지 않았다:
  벤더 캡처가 property bag보다 먼저 성공하면 가방을
  건너뛰므로, 부분 상태(설정/이미지/선택)만 저장하는
  일반 Save가 전체 상태를 담은 가방을 조용히 선점할
  위험이 있고 헤드리스로는 구분할 수 없다. Save/Load만
  있는 컨트롤은 발견 진단 줄에 이름이 남아 근거를 보고
  추가할 수 있다. Date/Currency/Decimal/Null 파라미터는
  자기 VARTYPE의 0으로 채우고, 파라미터 종류와 CLR
  타입이 어긋난 타입라이브러리 기본값(DateTime 기본값,
  Variant 문자열 기본값)이 발견 자체를 fault시키던 것도
  막았다. Windows 재확인 대기: 기존 F1Book/fpSpread
  유지(회귀 없음), 새 쌍/서명 형태 OCX가 있으면 내부
  편집 -> Save All -> Close -> 재열람 유지와 Output의
  vendor discovery/capture 줄.

- 후속 13(2026-12-16, 양쪽 브랜치 푸시됨: main 2b7cb1f, musevb/net10 24d6854): F1Book에서
  sheet1 편집 후 sheet2를 편집하고 빠져나오면 sheet2가
  초기화되고 sheet1의 1,1에 sheet2 입력이 들어가는
  증상(사용자 로그). 로그가 원인을 확정했다:
  Write(확장자 없는 경로, 1)과 Write(..., 2)는 파일이
  아예 생기지 않았고, Write(..., 3)만 8-22바이트 파일이
  생겨 그게 채택됐다. Formula One 포맷은 .vts(네이티브
  워크북)/.xls(Excel)/.txt(탭 텍스트, 값만)/.htm(HTML,
  데이터만) 순서라, 타입 3은 현재 시트만 담은 탭
  텍스트이고, 파일명 확장자가 FileType과 맞지 않으면
  컨트롤이 조용히 아무것도 쓰지 않는 것으로 보인다.
  수정 세 가지. (1) 추측 Type/Format 값과 임시 파일명
  확장자를 함께 바꾼다(1/.vts, 2/.xls, 3-4/.txt,
  5-6/.htm, 그 위 값은 워크북 확장자 교대, 교차 쌍과
  확장자 없음도 뒤에). 값 범위를 1..12로 넓혔고,
  타입라이브러리가 enum/FileType 상수로 값을 이름
  붙여 두면 추측 대신 그 값을 워크북 우선 순서로
  쓴다. (2) 호스트는 첫 비어 있지 않은 파일에서
  멈추지 않고 모든 시도 결과를 채점한다
  (VendorStateScoring: OLE 복합/ZIP 매직, 워크북
  확장자, 바이너리 비율, 로그 크기; 작은 텍스트는
  감점). 강한 워크북 페이로드에서만 조기 종료한다.
  복원 시도는 승리한 저장 타입과 같은 값을 맨 앞에
  두고 캡처 파일 확장자를 붙인다 — Read 타입 1로
  텍스트를 읽으면 "성공"하며 현재 시트에 로드되던
  경로 차단. (3) 종료 캡처가 쓴 블롭을 라이브 호스트에
  다시 로드하지 않는다: 캡처 지문을 기록해 두고,
  재구성 시 저장 블롭이 그 지문과 같으면 라이브
  상태가 원본이므로 reload를 건너뛴다(한 번 소비해
  이후 undo/redo는 정상 reload). Windows 재확인 대기:
  sheet1+sheet2 편집 -> Esc에서 sheet2 유지, Output에
  vendor Write(<file.vts>, 1) 또는 (<file.xls>, 2)
  성공과 score 줄, "captured from this live host, no
  blob reload" 줄.

- 후속 14(2026-12-16, 로컬 수정·미푸시 — 후속 13 푸시
  직후 사전 점검): (1) 강한 페이로드 판정이 사실상
  OLE/ZIP 매직 탐지기라 현실적인 네이티브 .vts(2-4KiB,
  바이너리 ~20%, 점수 ~570-595)는 절대 strong이 아니었다
  — 매 캡처마다 .xls 시도가 뒤따라 OLE 매직(+1000)으로
  네이티브 워크북을 버렸고, .xls까지 실패하면 ~17회
  시도가 매번 전부 실행됐다. 바이너리 워크북 확장자
  페이로드는 strong으로 조기 종료한다(텍스트 내보내기가
  워크북 파일명만 쓴 경우는 제외). (2) 후보 간 채점:
  첫 후보의 약한 부분 내보내기가 뒤 후보의 워크북을
  시도조차 못 하게 막던 것을 전 후보 최고점으로.
  (3) 복원 순서 매칭을 같은 인덱스 int 우선으로
  (무관한 int 파라미터 오염 방지), ByRef read-back으로
  강제 변환된 캡처 타입을 복원 타입으로 기록, 복원
  read-back 불일치는 로그에 명시, load DispId를 블롭
  후행 필드로 저장해 발견이 고른 오버로드로 복원
  (구 블롭/구 IDE 양방향 호환). (4) enum 확장자 페어링을
  숫자값이 아닌 포맷 이름 기준으로. (5) 디자이너:
  불완전 property bag 캡처도 지문 기록, 캡처 지문은
  다음 재구성에서 무조건 소비/만료(동일 캡처 후
  undo/redo reload 스킵 방지), 동일 캡처(BlobInSync)는
  capture-pending 해제(매 Save All 전체 벤더 캡처
  반복 방지), 저장 캡처 실패는 pending 유지로 재시도,
  보존 호스트 재구성 시 변경된 스칼라/Font만 재적용
  (낡은 Sheet=1이 sheet2를 되돌리는 경로 차단).
  Windows 재확인 대기: sheet1+sheet2 편집 -> Esc에서
  vendor Write(<file.vts>, 1) 한 번으로 성공(score 줄)
  하고 .xls/텍스트 시도 줄이 따라오지 않는지, Save All
  반복 시 save capture 줄이 다시 찍히지 않는지,
  undo/redo 후 시트 상태가 그대로 따라오는지.

- 후속 15(2026-12-16, 로컬 수정·미푸시): 재테스트
  breadcrumb 마지막 줄이 vendor Write(<file.vts>, 5) —
  라이브러리 이름값 5(HTML 계열)가 확장자 페어링을
  못 받아 .vts로 잘못 짝지어졌고 거기서 IDE가 죽었다.
  벤더 Type/Format 시도를 1/.vts, 2/.xls, 3/.txt,
  4/.txt 네 가지로 고정하고, 라이브러리가 이름 붙인
  4 초과 값도 버린다. 교차 페어링/확장자 없음 시도도
  제거. 호스트는 파일이 하나라도 생기면 즉시 멈춘다
  (채점을 위한 추가 Write 호출 금지). Windows 재확인:
  sheet2 편집 -> Esc에서 죽지 않고, Output에 타입 5
  이상 시도 줄이 없으며 첫 파일에서 멈추는지.
- 후속 16(2026-12-16, 로컬 수정·미푸시): 추측 타입
  1~3은 파일이 안 생겼고 Write(<file.xls>, 4)에서 IDE가
  죽었다. 공개 자료에서 F1Book FileType 정확한 상수는
  확인 못 했다. 이제 Type/Format 값은 추측하지 않는다:
  타입라이브러리가 이름 붙인 워크북 상수(.vts/.xls/.xlsx
  이름) 중 최고 하나만, 그 이름이 뜻하는 확장자로 한 번
  시도한다. 이름 상수가 없으면 벤더 쌍을 거부하고
  property bag 폴백으로 간다. 크래시 블랙리스트
  (begin/done 마커)도 포함돼 있어 죽은 시도는 반복되지
  않는다.
- 후속 17(2026-12-16, 로컬 수정·미푸시): 후속 16의
  이름 워크북 상수(값 5)로 Write(<file.vts>, 5)를
  시도하자 IDE가 먹통이 됐다(사용자 breadcrumb).
  Excel/FormulaOne/Native/Workbook 같은 넓은 포맷
  단어는 안전한 워크북 값이라는 증거가 못 된다.
  이제 Type/Format 값은 상수/enum 멤버 이름에 정확한
  확장자 토큰 VTS/XLS/XLSX가 한 구간으로 들어 있을
  때만(F1FileVTS, F1FileXLS 등) 그 확장자로 한 번
  시도한다. 넓은 이름만 있거나, 타입라이브러리
  기본값에 exact-token 이름이 없으면 벤더 쌍을
  거부하고 property bag 폴백으로 간다. Type/Format
  파라미터가 없는 쌍(fpSpread SaveToFile)은 그대로다.
  Windows 재확인: F1Book 내부 편집 진입 후 변경 없이
  Esc/바깥 클릭으로 빠져나와도 먹통이 아니고, Output에
  vendor Write(<file.vts>, 5) 시도가 없으며, exact-token
  상수가 없으면 거부 진단(exact VTS/XLS/XLSX) 뒤
  property bag 폴백으로 끝나는지.
- 후속 18(2026-12-16, 로컬 수정·미푸시): 격리 Save
  헬퍼. VB6/Delphi(네이티브 컨테이너)는 컨트롤 Save를
  직접 호출하지만, 우리 .NET 디자이너에서는 F1Book의
  모든 in-process Save 형태(stream, raw OleSaveToStream,
  AxHost OcxState getter)가 uncatchable
  ExecutionEngineException으로 죽었다(후속 3 등). 살아
  있는 컨트롤은 다른 프로세스로 옮길 수 없으므로
  (in-proc 서버 마샬링은 IDE 안에서 실행된다) 상태를
  옮긴다: MuseVB.OcxSaveHelper(OCX와 같은 비트니스
  자식 프로세스, TypeLibHelper와 같은 격리 패턴)가
  VbAxHost/AxHost로 새 인스턴스를 호스팅하고, 디자이너가
  캡처한 저장 blob + 벤더 파일 blob + property bag +
  .frm 스칼라를 VB6 순서로 적용한 뒤 SaveOcxBlob을
  그 프로세스에서 호출한다(30초 타임아웃, 크래시/먹통
  CLSID는 %LOCALAPPDATA%\MuseVB\
  ocx-save-helper-blocklist.txt에 기록해 재시도 금지).
  성공하면 VB6가 썼을 canonical stream blob이 .frx에
  들어가 재열람이 벤더 Read에 의존하지 않는다. 헬퍼가
  죽으면 IDE는 살아남고 벤더/bag 캡처를 그대로 쓴다.
  정직한 한계: 헬퍼 입력이 완전할 때만(벤더 blob
  캡처 성공, 또는 완전한 bag) 헬퍼 blob을 채택한다.
  벤더 쌍이 없고 bag이 객체 값을 버린 경우의 셀 편집은
  헬퍼에 닿지 않으므로 기존 폴백(라이브 호스트 보존)이
  그대로다. in-process Save 재도입은 여전히 금지.
  Windows 재확인: F1Book 내부 편집 → Esc에서 IDE가
  죽지 않고, Output에 "isolated Save helper produced
  stream blob" 또는 실패 이유(crashed/timed
  out/refused/blocked)가 찍히며, Save All → Close →
  재열람에서 시트 상태가 유지되는지.
- 후속 19(2026-12-16, 로컬 수정·미푸시): 시트 셀
  디스패치 캡처. 후속 17에서 벤더 Write/Read가 거부되고
  F1Book은 property bag이 없으며 후속 18 헬퍼는 입력
  불완전 게이트에 걸려 실행되지 않아, 내부 편집 변경이
  Save All → 닫기 → 재열람에서 다시 초기화됐다(사용자
  확인). 셀 자체는 디스패치 상태이므로 직접 캡처한다:
  NumSheets/Sheet/LastRow/LastCol로 범위를 잡고 시트마다
  EntryRC(없으면 FormulaRC/TextRC/NumberRC) 인덱스
  속성으로 비어 있지 않은 셀을 읽어 'C' 태그 blob으로
  .frx OleObjectBlob에 저장, 재열람·런타임 모두
  LoadOcxBlob이 디스패치로 재생한다(시트 이름·활성
  시트 포함, 원래 활성 시트 복원). 캡처 순서:
  벤더 → 헬퍼(완전 입력) → 셀 → bag 폴백. 빈 캡처는
  저장된 셀 blob이 있을 때만 교체(시트 비우기)하고,
  스캔 상한(25만 셀) 초과 시 부분 캡처를 거부한다.
  대량 디스패치 동안 breadcrumb은 begin/done 한 쌍만
  남긴다. 정직한 한계: 서식·객체·인쇄 설정은 셀
  캡처가 운반하지 않는다(스칼라 동기화 + 벤더/bag/
  헬퍼가 우선). Windows 재확인: F1Book 내부 편집 →
  셀 입력 → Esc → Save All → Close → 재열람에서 입력
  유지, Output에 "sheet-cell capture: N non-empty
  cell(s)"와 재열람 "sheet-cell restore: N cell(s)
  applied" 줄.
- 후속 20(2026-12-16, 로컬 수정·미푸시): 셀 캡처는
  됐는데(112 bytes) 재열람에서 초기화 + 복원 줄 없음.
  원인 후보 셋을 모두 막았다: (1) 디자인 모드
  (ambient UserMode=False)에서는 시트 OCX가 셀 입력을
  거부하므로(내부 편집이 UserMode를 켜는 이유) 복원
  재생 동안만 UserMode=True로 뒤집고 끝나면 디자인
  ambient로 복원. (2) 재열람 시 blob이 호스트 핸들
  생성 전에 큐 flush로 적용돼, in-place 활성화가
  워크북을 다시 초기화하면 셀이 지워질 수 있어
  OnHandleCreated 뒤 한 번 더 재생. (3) FileName/
  NumSheets 스칼라가 셀 blob 뒤에 적용돼 워크북을
  초기화하지 않게 셀 blob일 때 건너뜀. 복원 줄이
  안 보인 건 별개 버그: 생성자 Rebuild의 비-dedup
  로그가 셸 구독 전에 유실돼, replay 버퍼(200줄)로
  구독 시 재생한다. Windows 재확인: 재열람 Output에
  "restore stored OleObjectBlob ... sheet-cell restore:
  N cell(s) applied" 줄과 셀 유지.
- 후속 21(2026-12-16, 로컬 수정·미푸시): sheet1/sheet2
  내용 뒤바뀜 + 시트 이름 다이얼로그, 그리고 VB6 원본
  프로젝트의 OCX 상태가 초기화돼 열림. (1) 캡처/복원
  모두 Sheet 설정 후 읽어 확인(안 붙으면 캡처 거부/
  해당 시트 셀 미적용 — 잘못된 시트에 읽고 쓰는 것이
  뒤바뀜의 정체). 시트 이름은 인덱스 기준을 가정하지
  않고 선택된 시트의 plain SheetName을 먼저 읽고,
  복원 이름 변경은 현재 이름과 같으면 건너뛰며(핸들
  전/후 이중 재생에서 다이얼로그 방지) 실제 변경은
  임시 이름을 거쳐 중복 이름 다이얼로그를 피한다.
  셀은 시트/행/열 순으로 정렬해 적용. (2) VB6 원본
  blob: AxHost depersist는 Load 실패를 삼키므로
  (Debug 출력뿐) 잘못된 slice를 넘기면 조용히
  초기화된다 — .frx slice가 항목 뒤 여유 바이트까지
  포함하면 길이 접두사가 붙은 slice가 아니라
  선언 크기 payload를 골라 넘기고, slice/declared/
  payload 길이를 Output에 남긴다. 또 OleObjectBlob이
  적용될 때는 셀 blob만이 아니라 VB6 원본 blob에서도
  FileName/NumSheets 스칼라를 뒤에 적용하지 않는다
  (디자이너+코드젠 동일; blob이 이미 운반). Windows
  재확인: sheet1/sheet2 각각 입력 → Save All → Close
  → 재열람에서 순서·이름·내용 유지 + 이름 다이얼로그
  없음, VB6 원본 F1Book 프로젝트가 저장된 시트 상태로
  열리고 Output에 "OcxState-before-create: slice ...
  declared ... payload ..." 줄.
- 후속 22(2026-12-17, 로컬 수정·미푸시): VB6 원본
  달력 프로젝트(Form1: F1Book 4개 + fpSpread 2개)가
  양식 없이 초기화된 OCX로 열림. 원본 .frm에는
  OleObjectBlob이 없다 — F1Book 상태는 _0.._35
  $"Form1.frx":offset 문자열 조각(각 DWORD 길이 접두사
  + ~1029자 ASCII 인코딩 워크북) + _count=36/_ver=2,
  fpSpread 상태는 이진 SpreadDesigner 속성이다.
  기존 파서는 $ 접두사를 몰라 조각을 Raw로 버렸고,
  _ 속성은 persistence key로 건너뛰었으며,
  SpreadDesigner는 그림으로 취급/미적용이었다.
  수정: $ 문자열 .frx 참조 파싱·저장 보존, 조각을
  .frm 순서대로 TrySetPersistedMember로 적용 후
  _count/_ver 적용(디자이너+코드젠), 이진 .frx 속성은
  payload를 byte[]로 late-bound 적용. Windows 재확인:
  달력 프로젝트를 열면 F1Book 양식과 fpSpread 양식이
  그대로 보이고, Output에 SpreadDesigner binary .frx
  property applied 줄.
- 후속 23(2026-12-17, 로컬 수정·미푸시): 후속 22 재테스트
  에서도 달력 프로젝트가 초기화 상태. 로그 증거: live host
  preserved (stored blob none), 조각/SpreadDesigner 적용 줄
  없음. 원인: 디자이너 _count/_ver 적용 분기가 보존 호스트
  스칼라 가드를 우회해, 재빌드마다 조각 없이 _count/_ver만
  live host에 다시 put — 컨트롤이 소비된 조각 버퍼로
  워크북을 재조립해 초기화. 또 StoredBlobFingerprint가
  OleObjectBlob만 봐서 조각/SpreadDesigner 상태가 "none"
  으로 보고되고 reload 판정에서 보이지 않았다. 수정:
  _count/_ver는 조각을 적용한 패스(includePersistedState)
  에서만 put, 지문은 모든 .frx 참조 속성+_count/_ver를
  포함(캡처 지문 비교는 OleObjectBlob 부분과 비교),
  조각 적용 로그(chunked $ string state applied N chunk(s))
  추가. Windows 재확인: 달력 프로젝트 열람 시 F1Book마다
  chunked $ string 줄(36 chunks)과 Ssheet SpreadDesigner
  줄, 양식 유지, 재빌드/내부편집 종료 후에도 유지.
- 후속 24(2026-12-17, 로컬 수정·미푸시): 후속 23 재테스트
  에서도 달력 프로젝트 초기화, 열람 시 Output 무출력,
  컨트롤 선택 후 live host preserved 줄만(지문 36조각
  전부 출력). 추적 결과 초기 적용은 있었으나 시점이
  문제: DesignCanvas 생성자 Rebuild가 조각을 큐잉하고
  EndInitOcx/EnsureOcx가 핸들 없는 상태(캔버스 미부모,
  in-place activation 전)에서 flush — 이후 핸들 생성
  activation이 워크북을 재초기화해 조각/SpreadDesigner
  를 덮음(sheet-cell pre-handle wipe와 동일 패턴).
  또 로그는 이중 재생에서 소실: 캔버스 재생이
  DocumentView로 들어가는데 MainForm 구독 전이라 버려짐.
  수정: 영속 멤버(조각/_count/_ver, 이진 .frx 속성,
  vendor/file blob)를 핸들 전 적용 시 기록해
  OnHandleCreated에서 순서대로 1회 재생, 이진 속성은
  디자이너·코드젠 모두 TrySetPersistedMember,
  DocumentView 진단 버퍼+구독 시 재생, 캔버스 재생
  버퍼는 1회 후 비움, 지문 로그는 요약(부분 수/총
  바이트/해시)으로 축약(비교값은 그대로). Windows
  재확인: 열람 즉시 chunked $ string(36 chunks) +
  SpreadDesigner + replaying persisted 줄, 양식 표시.
- 후속 25(2026-12-17, 로컬 수정·미푸시): 후속 24 재테스트
  로그가 결정적 증거를 줌 — F1Book "has no member
  '_0'..'_count'"(IDispatch 멤버가 아님), fpSpread
  SpreadDesigner dispatch put HRESULT 0x80020005
  (DISP_E_TYPEMISMATCH), 그런데 "chunked $ string state
  applied"/"SpreadDesigner binary .frx property applied"
  로그는 성공처럼 찍힘. VB6 컨테이너는 이 상태를
  IPersistPropertyBag::Load(IPropertyBag)로 로드한다:
  컨트롤이 _0.._N/_count/_ver/SpreadDesigner를 bag에서
  Read한다. 덤으로 IPersistPropertyBag IID가 틀려
  있었음(2240B3B0-91F9-11CE-9E35-00AA004BB851 →
  정답 37D84F60-42CB-11CE-8135-00AA004BB851, ocidl.h) —
  그래서 항상 "IPersistPropertyBag not implemented"로
  보였고 bag Save 폴백도 한 번도 동작한 적 없음.
  수정: 호스트 LoadPersistedPropertyBag(큐잉+핸들 전
  재생 포함)이 .frm 속성 집합 전체(조각 BSTR, 이진
  payload, Font StdFont, 타입 스칼라, _ExtentX/_Version/
  _StockProps/_count/_ver; extender 지오메트리 제외)를
  ServingPropertyBag으로 서빙해 Load 호출, IErrorLog
  수집, HRESULT+served/missed read 로그, 실패 시
  "persisted state NOT applied" 명시(성공 로그는 성공
  HRESULT에서만). 이진 payload가 VB6 객체 형식
  (CLSID GUID+DWORD 크기+스트림 데이터, 달력
  SpreadDesigner 464B가 이 형태)이면 객체 생성+
  persist stream Load로 dispatch 객체 서빙, 실패 시
  원본 byte[](VT_ARRAY|VT_UI1) 폴백+로그. 디자이너
  CollectPersistedBagEntries와 코드젠
  EmitPersistedPropertyBag가 같은 집합을 수집하고,
  조각/이진/_count/_ver dispatch put과 거짓 applied
  로그는 제거. IdeCheck IID 핀 정정+IErrorLog 추가.
  Windows 재확인: 달력 프로젝트 열람 시 F1Book마다
  "IPersistPropertyBag.Load -> HRESULT 0x00000000;
  served N read(s): _ExtentX, _0, ..." 줄, Ssheet도
  SpreadDesigner served, 양식이 그대로 보임. missed
  reads가 있으면 그 이름이 다음 증거.

- 후속 26(2026-12-17, 로컬 수정·미푸시): 후속 25 적용 후
  달력 프로젝트 열람 시 IDE가 힙 손상 0xc0000374로 종료.
  종료 직전 COMException은 SpreadDesigner payload GUID
  {F6F07540-42EC-11CE-8135-00AA004BB851} 생성 실패
  (REGDB_E_CLASSNOTREG; StdFont CLSID
  0BE35203-8F91-11CE-9DE3-00AA004BB851이 아님 — StdFont는
  oleaut32 등록). 근본 원인: IPropertyBag.Read/Write의
  `ref object` + MarshalAs(Struct) VARIANT 마샬링.
  Read는 [in,out]이지만 진입 시 pVar->vt(요청 타입)만
  유효하고 payload union은 미초기화/0이며, 런타임
  마샬러가 들어온 VARIANT를 CLR 객체로 변환하고
  VariantClear해 vt=VT_BSTR/VT_DISPATCH/VT_ARRAY의
  쓰레기 포인터를 해제함. Write는 [in]인데 ref object가
  호출자 VARIANT를 다시 써서 호출자의 VariantClear와
  이중 해제가 됨. 수정: VARIANT 파라미터를 bare IntPtr로
  바꾸고 FillBagVariant(요청 vt 존중, 들어온 payload를
  읽지도 지우지도 않고 16바이트 전체 덮어씀, 소유권은
  호출자로 이전)/ReadBagVariant(호출자 소유 유지, 복사만)
  로 수동 처리. 타입이 안 맞는 값(객체 요청에 SAFEARRAY,
  문자열 CCW 등)은 DISP_E_TYPEMISMATCH로 답하고
  VARIANT를 건드리지 않음. 재구성 실패한 객체 payload는
  UnreconstructedBagObject로 감싸 명시적 byte-array
  요청에만 원본을 서빙. IPersistPropertyBag.Load의
  errorLog는 object가 아닌 IErrorLog 타입으로 전달.
  Load/Save 전후와 bag Read/Write마다 breadcrumb(속성명+
  요청 vt) 기록. Windows 재확인: 달력 프로젝트 열람 시
  IDE 유지, F1Book마다 Load HRESULT+served read 줄,
  Ssheet는 SpreadDesigner missed read(vt 명시) 또는
  served, 양식 표시 여부. 종료 시 breadcrumb 마지막
  IPropertyBag.Read 줄이 증거.
