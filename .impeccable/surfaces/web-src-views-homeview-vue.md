---
version: 1
slug: "web-src-views-homeview-vue"
primary_target: "web/src/views/HomeView.vue"
related_targets: ["web/src/components/ApplyPanel.vue","web/src/components/compare/TableTree.vue","web/src/components/compare/RowCompare.vue"]
---

# 홈 화면(`/`) 표면 브리프

- 범위: web/src/views/HomeView.vue와 그 안의 원인 트리·행 비교·적용 상자. 모드: Operate.
- 사용자와 일: SQL Server DBA·개발자가 DML을 원본에 돌리기 전에 "무엇이·왜·얼마나" 바뀌는지 읽고 [원본에 적용] 또는 [미리보기 취소]를 고른다. 졸업 심사위원은 같은 화면을 시연으로 본다.
- 바꾸지 않는 것: D안 테이블 단위 원인 트리(2026-11-18 확정), r3 색 토큰과 글꼴(Pretendard·JetBrains Mono), 네이티브 확인 dialog와 원본 DB 이름 입력, 전파 그래프 자체.
- 고른 시안: docs/mockups/r4/a-review.html(2026-12-09 사용자 선택 "시안 A로").
- 미결: "값 봄" 표시를 미리보기별로 서버에 남길지(지금은 화면 상태만).

## Direction contract

THESIS: 원인 트리가 화면의 주인공이고, 추론으로 설명된 테이블은 값을 확인하며 읽는다. 위(편집기+적용 상자)·가운데(트리)·아래(값) 세로 3단을 버리고, 트리와 근거를 나란히 전체 높이로 둔다.

OWN-WORLD: r3 초록 계열 토큰 그대로(바탕 #f5f6f4/#111715, 강조 #0e6b5b/#4fc3ab). 원인 색은 직접 회색 · FK 파랑 · 트리거 황색, 빨강은 삭제·파괴 동작에만. 표시 기호 −≠+, 실선=확실·파선=추론의 원인 레일. 둥근 8px, 알약 칩, 그림자 없음.

STORY: 문장 한 줄로 "몇 개 테이블 몇 행, 그중 몇 행은 어느 원인(확실/추론)"을 먼저 안다 → 트리에서 줄을 골라 오른쪽에서 경로와 바뀐 열을 본다 → 추론 줄은 "값을 확인했습니다"로 표시한다 → 오른쪽 아래에서 남은 확인과 조건을 보고 [원본에 적용…], 확인 상자에서 원인 점검과 DB 이름 입력으로 확정.

FIRST VIEWPORT: 메뉴 줄 아래 SQL 한 줄(실행 뒤 접힘, [SQL 펴기]). 그 아래 두 칸: 왼쪽(나머지 폭) 원인 문장 20px → 보기 탭 [원인 트리 | 발동 묶음 n | 전파 그래프] → 원인 트리(값 확인 열 포함). 오른쪽 480px(1360 이하 420px) 위는 고른 테이블 이름·연산·확신도·경로·바뀐 열부터의 행 비교·확인 표시, 아래 고정 칸은 확인 진행 알약·조건 한 줄·"적용하면 원본 X에서 n행이 바뀝니다"·[미리보기 취소] [원본에 적용…].

FORM: 시안 A 검토대(구조 후보 6개 중 4번, 추첨 선두). seed:7db3893ac7d220d0

SIGNATURE: 원인 레일(줄그림 문자 대신 선으로 그린 들여쓰기)과 추론 줄의 "값 봄" 표시가 확인 상자의 원인 점검으로 이어지는 흐름. 움직임은 상태 전환 150~250ms만.

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance
