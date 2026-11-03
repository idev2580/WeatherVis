# agents-log: Plan 1 Zarr 브리지

- 일시: 2026-11-03 17:56~18:30
- 범위: Plan.md "Plan 1. Zarr 브리지 (GDExtension + TensorStore)"
- 결과: 코드 완성, C# 검증 완료. **네이티브 컴파일 스파이크는 미실시(차단)** — 아래 참조.

## 작업 내용

- `tools/make_fixtures.py` 신규: 합성 WeatherBench2형 zarr v2 3종 생성
  (`data/samples/mini_gt.zarr`, `mini_forecast.zarr`, `mini_ensemble.zarr`).
  해석적 필드(사인파+리드타임 바이어스+멤버 스프레드)로 파생값 검증에 재사용 가능.
- `native/src/zarr_bridge.h/.cpp` 신규: GDExtension 클래스 `ZarrBridge`
  (open/close/schema_json) + C ABI(`wz_open/close/schema_json/read_f32/read_f64`).
  스키마 열거는 `.zarray` 마커+`_ARRAY_DIMENSIONS` 파싱, 읽기는 TensorStore
  `Open`→`Dims(i).ClosedInterval`→`AllocateArray`→`Copy`→`memcpy` 구조.
- `native/SConstruct`, `native/zarr_bridge.gdextension`, `native/README.md` 신규.
- `scripts/Core/ZarrSchema.cs` (StandardDim, 별칭표), `IZarrReader.cs`,
  `NativeZarrReader.cs` (NativeLibrary+P/Invoke, GCHandle 핀 고정),
  `ZarrBridgeMock.cs` (픽스처와 동일한 해석식 합성 리더) 신규.
- `docs/ADDITIONAL_SPEC.md` 신규: D-1.1~D-1.5 결정 기록.

## 검증

- `dotnet build` → 오류 0 (중간에 `Godot.Environment`/`System.Environment` 모호성 CS0104 발생 → `System.Environment` 완전수식으로 수정).
- Mock↔픽스처 독립 대조 (C# 콘솔 하네스 in /tmp, 파이썬이 실제 zarr 읽기):
  `t[0,0,0,0,0,0]=269.005`, `t[5,2,2,1,8,15]=280.19617`,
  `t[2,1,0,0,4,7]=266.63953`, `gt t2m[0,0,:4]=280.0` 전부 일치.
- 미실시: C++ 컴파일 (이 환경에 godot-cpp/TensorStore 없음, `godot` 바이너리 없음).
  `native/README.md`에 스파이크 조건 명시.
- `.venv` (프로젝트 내, zarr 2.18.2+numpy) 생성 — 픽스처 재생성용.

## 결정/가정

- `Godot.NET.Sdk 4.7.2`, `net8.0` (Plan 0 로그와 동일).
- zarr v2 디렉토리 저장소 전제, `_ARRAY_DIMENSIONS` 규약 사용 (D-1.1).

## 다음 단계

- Plan 2 데이터셋 모델 + Import. 네이티브 스파이크는 개발機에서 최우선 수행 필요.
