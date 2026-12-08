# 시간축 버그 수정 — 데이터셋마다 다른 시간 기준 시점(epoch) 정규화

## 증상 (사용자 보고: NeuralGCM + ERA5를 올리면 오류)
실제 저장소 `wb2_era5_240x121_2020010100_372h.zarr`(GT)와 `wb2_neuralgcm_ens_240x121_2020010100_372h.zarr`(앙상블)로 재현했다.
- 프레임 95개: ERA5 63개와 NeuralGCM 32개가 서로 다른 시각으로 따로 잡혔다. 정상은 63개.
- 첫 프레임이 1959-01-18 00:00으로 표시됐다. 정상은 2020-01-01 00:00.
- CRPS(squared_error 포함)가 전부 NaN이었다. GT를 찾지 못했다.

## 원인
- 시간 좌표의 units가 저장소마다 다르다.
  - ERA5: `hours since 1959-01-01`, 값 534720.
  - NeuralGCM: `hours since 2019-12-15`, 값 408.
  - 둘 다 2020-01-01 00Z인데, 코드는 time 값을 원시 숫자 그대로 비교했다(Load 범위, 프레임 합집합, GT 매칭 모두).
- 표시는 첫 데이터셋의 units 하나로만 했다. 그래서 NeuralGCM의 408이 "1959년 기준 408시간"인 1959-01-18로 보였다.
- 리드 좌표도 units 속성을 무시하고 값을 그대로 시간으로 썼다. 이번 샘플은 hours라 문제가 없었지만, ns로 저장된 저장소였다면 틀렸다.

## 수정
- `TimeUtils`:
  - 공통 시간축 `CanonicalUnits = "hours since 1959-01-01"`을 정했다. WB2 기준 epoch이고, ERA5와 테스트 픽스처는 값이 그대로다.
  - `TryToCanonicalHours`: "<단위> since <날짜>"를 공통축 시간으로 변환한다. 부동소수 잡음은 마이크로시간 단위로 반올림한다.
  - `LeadHoursPerUnit`: 리드 units(ns/us/ms/s/min/hours/days, 없으면 hours)를 시간으로 변환한다.
- `DatasetRegistry.Build`: 가져올 때 time 값을 공통축으로 바꾸고 `TimeUnit = CanonicalUnits`로 둔다. 리드는 units에 맞게 시간으로 바꾼다.
  - units를 해석할 수 없으면 기존처럼 원래 값을 그대로 쓴다(U-3 미결 사항 그대로).
- 저장소 안의 인덱스는 바뀌지 않으므로 읽기(SliceReader)는 영향이 없다.
- 디스크 캐시 키는 시간 값으로 만들기 때문에 수정 전 캐시와 겹치지 않는다(잘못된 캐시 적중 없음).

## 검증
- 재현 하니스(임시, 검증 후 삭제): 프레임 63개, 첫 프레임 2020-01-01 00:00, CRPS 0.011~4.59.
- 회귀 §32(신규), ALL PASS:
  - 408h since 2019-12-15 == 534720h since 1959-01-01.
  - days 단위 변환, units 없음이면 원래 값 유지, ns 리드 변환.
  - epoch과 리드 단위를 바꿔 내보내는 `EpochShiftReader`로 가져와도 원본과 시간축·리드가 같다.
  - 프레임이 시각 기준으로 합쳐지고, squared_error가 GT를 찾는다.
- `dotnet build` 경고 0, 오류 0. headless/GPU NativeSmoke 전부 PASS.
