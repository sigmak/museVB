# 13-Hybrid

하이브리드 H1 샘플: VB6 폼/코드 그대로에 .NET 타입을 직접 선언한다.

- `Imports System.Collections.Generic` / `Imports System.IO`
- `Dim names As New List(Of String)`, `Dictionary(Of String, Long)`
  (`Long`은 VB6 32비트 의미 유지 → `List<int>` 계열)
- `For Each`로 .NET 컬렉션 순회
- 정적 멤버 `Path.Combine`, `File.WriteAllText`/`ReadAllText`
- `Dim path As String = ...` 초기화 문법

IDE에서 `Hybrid.vbp`를 열어 Make/F5, 또는
`musevbc samples/13-Hybrid/Hybrid.vbp <출력폴더>`.
