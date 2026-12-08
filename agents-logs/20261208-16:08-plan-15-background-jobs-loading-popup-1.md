# 2026-12-08 — Plan 15: 백그라운드 작업 기반 + 로딩 팝업

## 목표
항목 2 (A-15): 로딩을 메인 스레드에서 하지 않고, 진행 바 또는 회전 표시가 있는 모달 팝업과 취소 버튼을 제공한다. 취소하면 이전 상태를 유지한다.

## 설계
- 경계: 워커는 읽기와 계산만 해서 새 객체를 만든다. `AppState` 변경은 `await` 이후 메인 스레드에서만 한다.
  - Godot .NET의 SynchronizationContext 덕분에 `await`는 메인 스레드로 복귀한다.
- 취소: `CancellationToken`을 변수(읽기 단위)마다 확인한다. TensorStore 호출 한 번은 중간에 끊을 수 없으므로, 팝업은 "Cancelling…" 상태로 현재 읽기가 끝날 때까지 기다린다.
- 짧은 작업: 즉시 `root.GuiDisableInput`으로 입력을 막고, 팝업은 150ms가 지나야 띄운다(깜빡임 방지).
- 모달 중첩: Import 다이얼로그(exclusive) 위에서는 팝업을 다이얼로그의 자식으로 옮겨서 띄운다(Godot의 exclusive 자식 제약 때문).

## 변경
- 신규 파일:
  - `scripts/Core/JobProgress.cs`
  - `scripts/UI/JobRunner.cs`, `scripts/UI/LoadingPopup.cs`, `scripts/UI/Spinner.cs`
  - `scenes/LoadingPopup.tscn`
- `scenes/Main.tscn`에 `JobRunner`와 `LoadingPopup` 인스턴스를 추가했다. `Main.cs`는 패널에 `Jobs`를 전달한다.
- `AppState`: `Load`를 `PrepareLoad`(워커)와 `CommitLoad`(메인)로 나눴고, `Cache`·`Derived`는 커밋 때 통째로 교체한다.
- `DerivedStore.Precompute(registry, cache, outcome, ct)`.
- `DatasetRegistry`: `Import`를 `Build`(워커)와 `Add`(메인, GT 중복 재검사)로 나눴다.
- `DatasetListPanel`, `ImportDialog`(probe와 import), `DatasetLoadPanel`(load)이 `JobRunner.Run`을 거친다. JobRunner가 없으면 동기로 실행한다.
- 테스트: 회귀 §30, NativeSmoke `CheckLoadingPopup`(SlowReader), 스크린샷 `-loading.png`.

## 검증
- `dotnet build` 경고 0·오류 0, 회귀 ALL PASS.
- headless NativeSmoke: CONVENTION/SPHERE/UI/LOADING POPUP/NATIVE PASS.
- GPU 스크린샷: "Loading data" 팝업에 "Reading mini_ensemble.zarr · temperature", 진행 바 67%, 스피너, Cancel이 보인다.

## 남은 것
- Texture2DArray 업로드는 여전히 메인 스레드에서 한다(Godot 텍스처 생성). Plan 16에서 셀 간 공유와 함께 정리한다.
