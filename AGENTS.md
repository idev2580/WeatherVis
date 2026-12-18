# WeatherVisGodot

`docs/SPEC.md`과 `docs/ADDITIONAL_SPEC`의 명세에 의해 개발될 기상 데이터(WeatherBench2) 시각화 프로그램 프로젝트.

## Conventions
- 계획은 `Plan.md`에 기록하며, 완료된 계획은 하나씩 체크표시할 것
- 추가 라이브러리가 필요하면 `ALLOWED_LIBRARIES.md`를 확인하고, 없는 라이브러리라면 사용자에게 물어보고 거기에 추가하면서 프로젝트에 사용할 것
- 계획을 실행할 때마다 그 개발 이력을 `agents-logs/{YYYYMMDD}-{hhmm}-plan-{계획 번호}-{계획 이름}-{이슈 혹은 중점}-{번호}.md` 형태로 기록할 것.
    - **파일명·디렉터리명에 `:`(콜론)을 절대 넣지 말 것.** Windows에서 `:`는 파일명에 쓸 수 없어 체크아웃이 깨진다. 시각은 `hhmm`처럼 콜론 없이 쓴다. (`< > " / \ | ? *` 등 Windows 금지 문자도 마찬가지)
- 개발 도중 Spec의 명세에서 부족한 부분이 있었을 경우, 바로 사용자에게 질문하고, `docs/ADDITIONAL_SPEC.md`에 기록
    - `docs/SPEC.md`는 절대 수정하면 안되나, `docs/ADDITIONAL_SPEC.md`는 수정해도 된다.
    - **다만, 반드시 사용자에게 질문하고 사용자가 결정한 대로만 기록하며, 사용자가 None of above로 답변한 모든 경우에 대해서 어떻게 하는게 좋을 지를 다시 물어보며 사용자의 답변을 기다리고 그 동안 모든 개발을 중단한다.(사용자가 직접 답변을 줄 수 있도록 한다.)**
