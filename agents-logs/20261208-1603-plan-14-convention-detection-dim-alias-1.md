# 2026-12-08 16:03 — Plan 14: Init/Valid-time 자동 판별 + 차원 이름 매핑 수정

## 목표
- 항목 3 (A-16): 데이터셋에서 컨벤션을 자동 판별한다. 판별에 실패하면 Init-time(추정)으로 두고, 접힌 옵션에서 바꿀 수 있게 한다.
- 계획 검토 중 발견한 `forecast_reference_time` 오매핑을 수정한다(사용자 지시: 옳다고 보는 방향으로 수정 후 설명).

## 변경
- `native/src/zarr_bridge.cpp`: 배열마다 `"attrs":{...}`(문자열 속성 전부, `_ARRAY_DIMENSIONS` 제외)를 내보낸다. `EscapeJson`에 제어문자 `\uXXXX` 처리를 추가했다. `cmake --build native/build/cmake-debug`로 Linux debug `.so`를 다시 빌드했다.
- `scripts/Core/ZarrSchema.cs`:
  - `ZarrArraySchema.Attrs`와 `Attr(key)`를 추가했다.
  - 별칭: `forecast_reference_time`을 PredictionTimedelta에서 Time으로 옮기고, `forecast_period`를 PredictionTimedelta로 추가했다.
  - `DimNames.FindCoord(schema, role)`를 추가했다.
- `scripts/Core/NativeZarrReader.cs`: `attrs`를 파싱한다.
- `scripts/Core/DatasetRegistry.cs`:
  - time/lat/lon/lead/level 좌표를 역할로 찾는다.
  - time 단위는 실제 time 좌표의 `units`를 우선 사용한다.
  - `IsForecastSchema`와 `IsDataVariable`(위경도 축이 있는 rank≥2 배열만 변수로 인정)을 추가했다.
- `scripts/Core/ConventionDetector.cs`(신규): 규칙 5단계, 결과는 `ConventionGuess(Convention, Confident, Reason)`.
- `scenes/ImportDialog.tscn`, `scripts/UI/ImportDialog.cs`:
  - 판별 결과 라벨과 접힌 "Change time convention"(FoldableContainer)을 추가했다.
  - GT에서는 숨긴다.
  - 수동으로 바꾸면 "(set manually)"로 표시한다.
  - 경로를 입력만 하고 Import를 누르면 그 자리에서 판별한다.
- 픽스처:
  - `data/samples/mini_forecast.zarr`, `mini_ensemble.zarr`의 `time/.zattrs`에 `long_name: "valid time"`을 추가했다.
  - `tools/make_fixtures.py`와 `ZarrBridgeMock`도 같은 내용으로 맞췄다.
  - 이 픽스처들은 원래 valid-time으로 생성되었다(make_fixtures.py 주석).
- 테스트:
  - 회귀 §29: 규칙별, NeuralGCM attrs 모사, 별칭, 2D 좌표 제외, `RenamingReader`로 `forecast_reference_time` 축 Import.
  - NativeSmoke `CheckConventionDetection`, 스크린샷 모드에 Import 다이얼로그 이미지를 추가했다.

## 검증
- `dotnet build` 경고 0·오류 0, 회귀 ALL PASS.
- headless NativeSmoke: CONVENTION/SPHERE/UI/NATIVE PASS.
- GPU 스크린샷: 실제 NeuralGCM 경로에서 "Init-time (estimated: no clue in the store; assumed WeatherBench2 forecast default)"가 표시되고, 접힌 옵션과 Ensemble dim=realization이 자동 선택된다.

## 메모
- 실제 WB2 샘플(ERA5/NeuralGCM)의 time 속성은 `units`·`calendar`뿐이라 규칙 ①~④에 해당하지 않는다. NeuralGCM은 기본값 Init으로 들어가며, 이는 WB2 예보 저장 방식과 일치한다.
- release `.so`는 이 장비에 원래 없었다(debug만 존재). 다른 플랫폼은 각자 다시 빌드해야 한다.
