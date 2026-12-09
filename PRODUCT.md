# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

- **주 사용자: SQL Server를 다루는 DBA·개발자.** INSERT·UPDATE·DELETE나 저장 프로시저 호출을 원본에 돌리기 직전, 그 문장이 FK 연쇄와 트리거를 타고 어디까지 번지는지 확인하려는 사람이다. 화면 판단은 이 사람의 실제 작업을 먼저 본다(2026-12-09 사용자 확인).
- **함께 보는 사람: 졸업 심사위원.** 같은 화면을 시연으로 본다. "Redgate SQL Data Compare와 뭐가 다르냐"가 가장 강한 반론이라, 원인 귀속이 첫 화면에서 보여야 한다(docs/architecture.md §1.5, 2026-11-18 결정).
- 2026-11-18 화면 구조를 고를 때 가정한 사용자 유형은 현업 DBA·심사위원·주니어 개발자 셋이다. 실제 사용자 테스트가 아니라 가정한 추정 평가였다.

## Product Purpose

SQL Server에서 문장을 실행하기 전에, 원본을 복제한 샌드박스 DB에서 실제로 실행해 결과를 한 화면에 보여 주고, 결과가 같을 때만 원본에 적용한다(README 개요).

- **무엇이 바뀌나:** 영향받은 모든 테이블의 행 단위 before/after (G1)
- **왜 바뀌었나:** 각 변경을 일으킨 문장·FK·트리거와 전파 단계 (G2)
- **얼마나 바뀌나:** 테이블별 건수, 거부·경고
- **결정:** 사용자가 [원본에 적용] 또는 [미리보기 취소]를 고른다. [적용]은 원본에서 같은 SQL을 다시 실행하고, 커밋 전 최종 차이가 미리보기와 다르면 롤백한다 (G3)

성공은 사용자가 실행 전에 "무엇이, 왜, 얼마나" 바뀌는지 알고 [적용]·[취소]를 확신 있게 고르는 것이다.

## Positioning

실제 실행 자체는 신규성이 아니다. 차별점은 결합에 있다: **기존 SQL Server DB에서, 실행 전에, 실제 엔진으로 실행한 결과로 모든 테이블의 행 단위 diff를 보여 주고, 각 변경을 일으킨 문장·FK·트리거와 그 전파 단계를 귀속해 함께 보여 준다.** 신규성 주장은 "원인·순서 귀속과 그 시각화"에 둔다(docs/architecture.md §0, §1.5). 행 비교만으로는 Data Compare와 구별되지 않는다.

## Operating Context

- 흐름: [샌드박스 새로 고침]으로 기준선 만들기 → 편집기에 SQL 쓰고 Ctrl+Enter → 가운데 원인 트리에서 무엇이 왜 바뀌는지 보기 → 줄을 골라 아래 창에서 행 비교(원본 | 적용 후), 보조 탭으로 발동 묶음·전파 그래프 → 오른쪽 위 [원본에 적용](원본 DB 이름 입력 확인 상자) 또는 [미리보기 취소].
- 미리보기는 한 번에 하나만 돌고 30분 뒤 만료된다.
- 원본은 같은 인스턴스(SingleServer) 또는 원격 서버의 백업을 내 PC Docker로 가져온 샌드박스(Split)다.
- 실행: Host(ASP.NET Core, 127.0.0.1:5080)가 웹 화면을 함께 내보낸다. 개발은 Vite 개발 서버(5273), `?fixture=dm2` 같은 시험 데이터로 서버 없이 화면을 연다.

## Capabilities and Constraints

- 문장: INSERT·UPDATE·DELETE(여러 문장, GO 배치)와 `EXEC 스키마.이름 @매개변수 = 값` 호출. SELECT, MERGE, OUTPUT 절, 변수·제어 흐름, 동적 SQL, DDL, TRUNCATE, 트랜잭션 제어, 다른 DB 참조는 규칙 ID·위치와 함께 거부한다.
- 원인 귀속: FK 연쇄는 확정(`certain`), 트리거는 추론(`inferred`), 정할 수 없으면 후보(`ambiguous`), 후보가 없으면 `unexplained`. 감사 로그에 흔적이 없는 트리거는 "관측 안 됨". 화면의 순서는 실행 순서를 보장하지 않는다.
- **확정된 화면 구조(2026-11-18, D안):** 가운데 테이블 단위 원인 트리(테이블당 한 줄, 숫자는 순변경이라 열 합 = 맨 위 합계, 들여쓰기 = 원인 관계, 같은 행을 여러 원인이 바꾸면 펼쳐서 모든 경로). 아래 창은 행 비교와 보조 탭(발동 묶음, 전파 그래프). 오른쪽 위 적용 상자. 구조를 바꾸는 제안은 이 결정과 신규성 주장에 맞는지 따로 밝힌다.
- 적용 확인: 네이티브 `<dialog>`에서 원본 DB 이름을 입력해야 확정된다(N4 §6). 2026-11-23 리디자인 때도 이것을 유지했다.
- 대량 변경: 행 이미지 10만 개를 넘으면 키와 건수만 보이고 [적용]을 막는다.
- PostgreSQL 16~18은 미리보기만(INSERT·UPDATE·DELETE). [적용]·CALL·Split은 없다.
- 스택: .NET 10 Host + Vue 3.5 + Vite 6 + TypeScript + Pinia, CodeMirror 6, Vue Flow + dagre, AG Grid Community(D6). 실행 파일의 CSP는 `font-src 'self'`라 글꼴은 npm으로 묶는다.
- 1인 개발. 회사 업무 DB는 쓰지 않고 공개 샘플 DB(AdventureWorks, CascadeLab, pubs)만 쓴다. 실제 운영 DB는 대상이 아니다.

## Brand Commitments

- 이름은 소문자 `db-ripple`.
- 화면 글은 한국어. 결론부터 짧게, 같은 사실은 한 곳에서만 말한다(web/README.md).
- 정보는 줄이지 않는다. 모든 수치·경고·근거는 지우지 않고 접거나 옮긴다(docs/mockups/r3/db-ripple-redesign.md).
- 위험한 동작(원본 적용)은 더 신중하게 보여야 한다.

## Evidence on Hand

- 실측 데모 시나리오 DM1(주문 DELETE, FK 연쇄 2개 + 0행 트리거), DM2(주문 상세 UPDATE, 트리거 사슬 12묶음), DM3(INSTEAD OF 거부), DM6(5만 행, 키만), DM7(드리프트): docs/architecture.md §10.7, `scripts/demo/demo.http`.
- 개발용 시험 데이터 22종: `web/src/dev/fixtures.ts`(dm1·dm2·dm3·dm6·dm7·dm2c·rej·building·split·stale·weak·unreachable·mismatch·outside·pgerror·first·settings·env·nosession·exec·execrej·execrb).
- 평가 결과(M1~M5, 대조군 B0~B2): docs/evaluation.md. 날짜별 검증: docs/test-reports/.
- 지난 시안: docs/mockups/(1라운드), docs/mockups/r2/(D안 바탕), docs/mockups/r3/(2026-11-23 리디자인). 화면 그림: docs/screens/.
- 사용자 후기, 고객, 실사용 통계는 없다. 지어내지 않는다.

## Product Principles

1. **원인이 주인공이다.** 무엇이 바뀌었는지보다 왜 바뀌었는지가 먼저 읽혀야 한다. 그것이 Data Compare와의 차이다.
2. **확실한 것과 추론한 것을 섞지 않는다.** 확신도(certain·inferred·ambiguous·unexplained, 관측 안 됨)는 늘 구별되어 보인다.
3. **숫자는 맞아떨어진다.** 트리 열의 순변경 합은 맨 위 합계와 같고, 발동 기준 숫자와 순변경 숫자를 섞지 않는다.
4. **원본을 건드리는 순간은 무겁게.** [적용]은 무엇이 몇 행 바뀌는지 보면서, 원본 이름을 직접 입력해야만 확정된다.
5. **정보는 숨기지 않고 접는다.** 정상일 때는 조용히, 문제가 있을 때만 크게.

## Accessibility & Inclusion

- 데스크톱 넓은 화면(1280~1440 이상), 한국어 화면만. 모바일은 범위 밖(2026-12-09 사용자 확인).
- 밝은·어두운 테마 모두 지원한다.
- `prefers-reduced-motion`이면 움직임을 모두 끈다.
- 키보드: Ctrl+Enter 미리보기, 원인 트리는 위아래 화살표·Enter로 고른다.
- 확신도는 색만이 아니라 선 모양으로도 구별한다.
