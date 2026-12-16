# CommonDialog 샘플

VB6 `MSComDlg.CommonDialog` (COMDLG32.OCX) 프로젝트를 그대로
여는 샘플이다. MuseVB은 내장 shim으로 구현하므로 OCX 파일,
등록, 32비트 프로세스가 필요 없다. `CancelError=True`에서
취소하면 VB6처럼 오류 32755 (`cdlCancel`)가 발생한다.
