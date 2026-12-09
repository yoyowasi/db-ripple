---
name: db-ripple
description: SQL 문장이 FK 연쇄와 트리거를 타고 어디까지 번지는지, 실행 전에 원인과 함께 보여 주는 검토대
colors:
  bg: "#f5f6f4"
  panel: "#ffffff"
  sunk: "#eef1ee"
  fg: "#17211e"
  muted: "#5f6d69"
  line: "#e1e6e2"
  ctl: "#84918c"
  tick: "#9aa6a1"
  accent: "#0e6b5b"
  accent-fg: "#ffffff"
  ok: "#1d7a4c"
  ok-bg: "#e3f3ea"
  warn: "#946010"
  warn-bg: "#fbf1dc"
  err: "#c4402e"
  err-bg: "#fbeae6"
  err-ink: "#9c2c1d"
  danger-fg: "#ffffff"
  del-bg: "#f9dcd6"
  del-fg: "#9c2c1d"
  add-bg: "#d9f0e2"
  add-fg: "#17643e"
  chg-bg: "#fbe9b8"
  k-direct: "#4f5d58"
  k-fk: "#2d62d6"
  bg-fk: "#e3ebfb"
  k-fires: "#a86d12"
  k-call: "#1d7a4c"
typography:
  display:
    fontFamily: "'Pretendard Variable', Pretendard, 'Malgun Gothic', 'Segoe UI', sans-serif"
    fontSize: "20px"
    fontWeight: 600
    lineHeight: 1.45
    letterSpacing: "-0.012em"
  headline:
    fontFamily: "'Pretendard Variable', Pretendard, 'Malgun Gothic', 'Segoe UI', sans-serif"
    fontSize: "17px"
    fontWeight: 700
    lineHeight: 1.3
  title:
    fontFamily: "'JetBrains Mono', 'Cascadia Mono', Consolas, 'D2Coding', monospace"
    fontSize: "15px"
    fontWeight: 700
    lineHeight: 1.35
  body:
    fontFamily: "'Pretendard Variable', Pretendard, 'Malgun Gothic', 'Segoe UI', sans-serif"
    fontSize: "13px"
    fontWeight: 400
    lineHeight: 1.5
    fontFeature: "'tnum'"
  label:
    fontFamily: "'Pretendard Variable', Pretendard, 'Malgun Gothic', 'Segoe UI', sans-serif"
    fontSize: "12px"
    fontWeight: 600
    lineHeight: 1.6
  data:
    fontFamily: "'JetBrains Mono', 'Cascadia Mono', Consolas, 'D2Coding', monospace"
    fontSize: "13px"
    fontWeight: 400
    lineHeight: 1.5
rounded:
  r: "8px"
  r-lg: "12px"
  pill: "99px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "12px"
  gx: "14px"
  lg: "16px"
  xl: "20px"
components:
  button:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.fg}"
    rounded: "{rounded.r}"
    padding: "4px 12px"
  button-hover:
    backgroundColor: "{colors.sunk}"
  button-primary:
    backgroundColor: "{colors.accent}"
    textColor: "{colors.accent-fg}"
    rounded: "{rounded.r}"
    padding: "4px 12px"
  button-ink:
    backgroundColor: "{colors.fg}"
    textColor: "{colors.panel}"
    rounded: "{rounded.r}"
    padding: "4px 12px"
  button-danger:
    backgroundColor: "{colors.err}"
    textColor: "{colors.danger-fg}"
    rounded: "{rounded.r}"
    padding: "4px 12px"
  apply-cta:
    backgroundColor: "{colors.fg}"
    textColor: "{colors.panel}"
    rounded: "{rounded.r}"
    padding: "6px 10px"
    height: "38px"
  input:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.fg}"
    typography: "{typography.data}"
    rounded: "{rounded.r}"
    padding: "2px 8px"
    height: "26px"
  chip:
    backgroundColor: "{colors.sunk}"
    textColor: "{colors.muted}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "0 6px"
  chip-err:
    backgroundColor: "{colors.err-bg}"
    textColor: "{colors.err-ink}"
  cause-fk:
    backgroundColor: "{colors.bg-fk}"
    textColor: "{colors.k-fk}"
    rounded: "{rounded.pill}"
    padding: "1px 7px"
  cause-direct:
    backgroundColor: "{colors.sunk}"
    textColor: "{colors.k-direct}"
    rounded: "{rounded.pill}"
    padding: "1px 7px"
  box:
    backgroundColor: "{colors.panel}"
    rounded: "{rounded.r-lg}"
  tree-row:
    height: "36px"
    padding: "0 12px"
---

# Design System: db-ripple

## Overview

**Creative North Star: "원인을 펼쳐 놓은 검토대"**

db-ripple의 화면은 문장 하나가 원본을 건드리기 전에 잠시 멈춰 서서 보는 검토대다. 판 위에는 원인 트리가 가장 넓게 펼쳐지고, 오른쪽 좁은 칸에는 고른 테이블의 경로와 바뀐 값, 그리고 맨 아래에 결정이 놓인다. 바탕은 아주 옅은 회녹색 종이(`bg`), 그 위에 흰 상자(`panel`)가 얇은 선 하나로 나뉘고, 그림자 없이 선과 옅은 면의 차이만으로 층을 만든다. 장식은 없다. 색은 원인과 연산과 판정을 말할 때만 쓴다.

밀도는 운영 도구답게 높다. 본문은 13px, 표 줄은 36px, 숫자는 모두 고정폭(`tnum`)이다. 대신 화면 맨 위 원인 문장만 20px로 크게 써서 "몇 개 테이블 몇 행, 그중 무엇이 어느 원인으로"를 한 문장으로 먼저 읽게 한다. 한국어 UI 글(Pretendard)과 SQL·식별자·값(JetBrains Mono)을 글꼴로 갈라, 사람이 읽는 말과 기계가 다루는 이름이 섞이지 않는다.

확신도는 색만으로 말하지 않는다. 같은 선 모양 문법(실선 확실 · 파선 추론 · 점선 모호 · 이중선 설명 안 됨)이 원인 레일, 확신도 열, 범례, 경로 알약, 확인 진행 알약까지 이어진다. 밝은·어두운 테마를 모두 지원하고(`<html data-theme>`, `web/src/lib/theme.ts`), 데스크톱 넓은 화면(1280~1440 이상)만 대상으로 한다. 터치·모바일은 범위 밖이다.

**Key Characteristics:**
- 회녹색 중립 바탕 위 흰 상자, 1px 선으로만 나눈 평평한 층
- 원인 색 셋(직접 회색 · FK 파랑 · 트리거 황색)과 파괴 빨강, 통과 초록 외에는 색을 쓰지 않는다
- 연산은 기호로 먼저 말한다: − 삭제 · ≠ 수정 · + 추가
- 확신도는 선 모양으로 구별한다(색은 보조)
- 한국어는 Pretendard, SQL·식별자·숫자 값은 JetBrains Mono
- 움직임은 상태가 바뀔 때만, 짧게(90~250ms), 움직임 줄이기 설정이면 전부 끈다

## Colors

차분한 회녹색 중립 위에 의미 색만 얹는 팔레트다. 모든 값은 `web/src/styles/main.css`의 `:root`(밝은)와 `:root[data-theme='dark']`(어두운)에 정의되며, 위 frontmatter는 밝은 테마 값이다. 어두운 테마 값은 `.impeccable/design.json`에 함께 적었다.

### Primary
- **깊은 청록(Deep Ledger Teal)** (`accent`): 브랜드 색. 포커스 링(2px), 고른 탭 밑줄, 링크, 커서, 선택 줄의 옅은 바탕(`accent` 9% 섞음), 끌기 구분선 강조에 쓴다. 채운 단추(`.btn-primary`)는 "샌드박스 새로 고침이 급함"이나 설정 저장처럼 안전한 주 동작에만 쓴다. 어두운 테마에서는 밝은 청록으로 바뀌고 그 위 글자(`accent-fg`)는 거의 검정이 된다.

### Secondary
- **FK 파랑(Cascade Blue)** (`k-fk`, 바탕 `bg-fk`): FK 연쇄로 바뀐 줄의 원인 꼬리표, 레일, 경로 알약, 그래프 간선. 다른 뜻으로는 쓰지 않는다.
- **트리거 황색(Trigger Amber)** (`k-fires`, 글자는 `warn`, 바탕 `warn-bg`): 트리거와 추론. 트리거 번개 표시, 추론 줄 레일, "아직 확인 안 함" 알약의 점선 테두리, 적용 후 칸에서 바뀐 값의 옅은 바탕(`k-fires` 14%). 작은 글자에는 `k-fires`가 흰 바탕 대비 4.5:1이 안 되므로 글자는 항상 `warn`을 쓴다.
- **직접 회색(Direct Slate)** (`k-direct`): 문장이 직접 바꾼 줄의 원인 꼬리표와 레일.

### Tertiary
- **파괴 빨강(Destructive Red)** (`err`, 글자 `err-ink`, 바탕 `err-bg`, 단추 글자 `danger-fg`): 삭제와 원본을 바꾸는 확정, 설명 안 된 변경, 거부와 오류. 확인 상자의 확정 단추(`.btn-danger`), 영향 문장, 확인 상자 제목의 경고 표시. 빨강 바탕 위 작은 글자는 반드시 `err-ink`(2026-12-09 진단에서 대비 4.5:1 확보용으로 추가).
- **통과 초록(Pass Green)** (`ok`, 바탕 `ok-bg`): 정상·통과·확인함. "값을 확인했습니다" 체크, 확인 진행 알약의 확인함, 적용 조건 충족 요약.

### 연산 색
- **삭제** (`del-bg` 바탕, `del-fg` 글자, 칩 `--del-mk`), **추가** (`add-bg`, `add-fg`, 칩 `--add-mk`), **수정** (`chg-bg`, 칩 `--chg-mk`). 원인 트리의 수정 숫자는 중립 잉크(`fg`)로 쓴다. 황색은 트리거·추론 몫이기 때문이다. 행 비교에서 한쪽에 없는 행은 `--hatch` 빗금으로 칠한다.

### Neutral
- **종이 바탕(Pale Sage Paper)** (`bg`): 앱 전체 바탕.
- **상자 흰색(Panel White)** (`panel`): 상자·표·입력·단추 바탕.
- **오목 면(Sunken Sage)** (`sunk`): 표 머리, 합계 줄, 마우스 올림, 칩 바탕, SQL 미리 보기 바탕.
- **잉크(Forest Ink)** (`fg`): 본문 글자, 그리고 [원본에 적용…]·[다시 실행] 같은 잉크 단추 바탕.
- **흐린 글자(Lichen Grey)** (`muted`): 보조 글자, 열 머리, 0 값의 `·`. `sunk` 위에서도 4.5:1을 지키도록 시안보다 진하게 잡았다.
- **선(Hairline)** (`line`): 상자 테두리와 줄 구분선.
- **조작 테두리(Control Edge)** (`ctl`): 단추·입력·팝오버 테두리, 행 비교 원본|적용 후 구분선.
- **눈금(Tick)** (`tick`): 경로 화살표, 스크롤 막대.

### Named Rules
**The 색은 원인을 말한다 Rule.** 파랑은 FK, 황색은 트리거·추론, 회색은 직접, 빨강은 삭제·파괴·설명 안 됨, 초록은 통과에만 쓴다. 다른 강조에 이 색을 빌려 쓰지 않는다.

**The 빨강은 마지막 단추에만 Rule.** [원본에 적용…]은 다음 단계가 확인 상자이므로 잉크(`fg`)로 칠하고, 빨강 채움은 확인 상자 안의 확정 단추 하나에만 둔다.

**The 작은 글자는 진한 쪽 Rule.** 의미 색 바탕 위 12~13px 글자는 선 색이 아니라 글자용 토큰(`warn`, `err-ink`, `add-fg`, `del-fg`)을 쓴다.

## Typography

**Display Font:** Pretendard Variable (Pretendard, Malgun Gothic, Segoe UI 순 대체)
**Body Font:** Pretendard Variable
**Label/Mono Font:** JetBrains Mono (Cascadia Mono, Consolas, D2Coding 순 대체)

**Character:** 둥글고 고른 한국어 산세리프와 합자를 끈(`font-variant-ligatures: none`) 개발자용 고정폭의 짝이다. 두 글꼴 모두 npm 패키지(`pretendard`, `@fontsource/jetbrains-mono`)로 묶어 앱이 직접 내보낸다. 실행 파일의 CSP가 `font-src 'self'`라 외부 글꼴 주소를 쓸 수 없다.

### Hierarchy
- **Display** (600, 20px, 1.45, -0.012em): 원인 문장(CauseLede) 하나. 굵은 숫자는 750. 1360px 이하에서 18px. `word-break: keep-all`로 한국어 단어를 가운데서 끊지 않는다.
- **Headline** (700, 17px, 1.3): 확인 상자 제목, 거부 상자 제목.
- **Title** (700, 15px, 1.35, mono): 오른쪽 칸에서 고른 테이블 이름(스키마는 400 흐린 색). 빈 상태 제목은 Pretendard 600 15px.
- **Body** (400, 13px, 1.5): 앱 기본 글자(`--fs`). 모든 숫자는 `tnum`. 설명 문단은 70ch 이내.
- **Label** (600, 12px, 1.6): 칩, 표 머리, 원인 꼬리표, 범례, 보조 설명(`hint`).
- **Data** (400, 13px, mono): SQL, 테이블·열 이름, 값, 입력란. 원인 트리 숫자 열은 14px mono, 합계 줄은 16px 700(1360px 이하는 14px).

### Named Rules
**The 이름은 고정폭 Rule.** 테이블·열·트리거 이름과 SQL, 값은 JetBrains Mono로, 그것을 설명하는 한국어는 Pretendard로 쓴다. 한 문장 안에서도 식별자만 고정폭으로 바꾼다(원인 문장의 `.nmx`, 0.86em).

**The 큰 글자는 하나 Rule.** 화면에서 20px 이상은 원인 문장과 적용 영향 문장의 굵은 숫자뿐이다. 큰 숫자 타일을 따로 만들지 않고 문장 속 굵은 숫자로 말한다.

## Layout

화면은 메뉴 줄(`--menu-h` 48px) 아래 꽉 찬 높이(`100dvh - 48px`, 최소 560px)를 쓰는 작업대다. 안쪽 여백 12px 16px, SQL 띠·알림·아래 판 사이 간격 12px.

- **위:** SQL 띠 한 줄. 미리보기가 나오면 한 줄로 접히고, 접힌 SQL은 편집기와 같은 구문 색(키워드 `code-kw` 600 · 숫자 `code-num` · 문자열 `ok`)으로 보인다. [SQL 펴기] 단추나 그 줄을 누르면 편집기가 펴진다. 높이 38px의 바에 상태·[다시 실행]이 붙는다.
- **아래 두 칸(틈 없는 한 판):** `grid-template-columns: minmax(0, 1fr) 480px`. 바깥 1px `line` 테두리와 12px 모서리는 판 하나가 갖고, 두 칸 사이는 1px `line` 선 하나다. 오른쪽 검토 칸은 바탕 한 단계(`bg`), 아래 결정 칸과 "값을 확인했습니다" 상자는 판 색(`panel`). 999px 이하에서는 위아래로 쌓고 선이 위로 간다. 왼쪽은 원인 문장(여백 18px 20px 14px) → 보기 탭[원인 트리 | 발동 묶음 | 전파 그래프] → 탭 내용이 스크롤된다. 오른쪽 검토 칸은 위가 스크롤되는 값 영역(여백 18px), 아래가 위 선으로 나뉜 고정 결정 칸(여백 16px).
- **중단점:** 1360px 이하에서 오른쪽 칸 420px, 원인 문장 18px, 표의 막대·값 확인 열이 좁아진다. 999px 이하에서는 한 칸으로 쌓이는 비상용 배치가 있지만 지원 대상은 아니다.
- **간격 리듬:** 4 · 6 · 8 · 10 · 12 · 14(`--gx`) · 16 · 18 · 20px. 카드·탭 도구의 가로 여백은 `--gx`.
- **표 밀도:** 원인 트리 줄 36px(문장 줄 34px, 트리거 줄 30px, 머리 32px, 합계 42px), 칸 여백 0 12px. 행 비교 칸 4px 12px.
- 긴 내용은 칸 안에서 스크롤하고(`overscroll-behavior: contain`) 이웃 칸을 밀어내지 않는다. 알림 묶음은 34vh까지.

## Elevation & Depth

평평하다. 층은 바탕(`bg`) → 상자(`panel`, 1px `line` 테두리) → 오목 면(`sunk`)의 세 단계 명도 차이와 1px 선으로만 만든다. 상자·표·카드·단추에는 그림자가 없다. 그림자는 내용 위에 떠서 다른 것을 가리는 층, 곧 팝오버와 모달에만 있다.

### Shadow Vocabulary
- **떠 있는 팝오버** (`box-shadow: 0 8px 24px rgb(0 0 0 / 0.18)`): 미리보기 정보 팝오버, 샌드박스 상태 팝오버.
- **모달 확인 상자** (`box-shadow: 0 12px 32px rgb(0 0 0 / 0.25)`, `::backdrop` `rgb(10 14 22 / 0.45)`): 원본 적용 확인 `<dialog>`.
- **그래프 노드 선택 링** (`box-shadow: 0 0 0 1px/2px var(--accent)`): 그림자가 아니라 테두리 대용의 링이다.

### Named Rules
**The 뜨는 것만 그림자 Rule.** 화면에 붙어 있는 면은 그림자를 갖지 않는다. 다른 내용을 덮는 팝오버와 모달만 그림자로 떠 있음을 알린다.

## Shapes

부드럽지만 단단한 모서리다. 상자는 12px(`--r-lg`), 단추·입력·작은 칸·배너는 8px(`--r`), 꼬리표·칩·알약·간선 이름표는 완전한 알약(99px)이다. 테두리는 1px가 기본이고, 그래프 노드·범례 표본만 1.3~1.6px로 조금 굵다.

원인 레일은 이 시스템의 고유한 형태다. 줄그림 문자 대신 1.5px 선으로 들여쓰기를 그리고, 자식으로 꺾이는 마디는 9px 폭에 아래 왼쪽 모서리 5px로 둥글린 'ㄴ' 모양이다. 선의 색은 원인 색(`--c`), 선의 모양은 확신도를 따른다(추론이면 파선).

### Named Rules
**The 선 모양이 확신도다 Rule.** 실선 = 확실, 파선 = 추론, 점선 = 모호, 이중선 = 설명 안 됨, 긴·짧은 혼합 파선 = 확실·추론 섞임. 이 문법은 레일, 확신도 열, 범례, 알약 테두리(추론·미확인은 `border-style: dashed`), 원인 비율 막대(추론은 줄무늬)에 똑같이 적용한다.

## Components

### Buttons
기능에 따라 채움 색이 갈리는 조용한 단추다.
- **Shape:** 8px 모서리, 1px `ctl` 테두리, 500 13px Pretendard, 여백 4px 12px(작은 단추 2px 8px). 단축키는 단추 안에 12px mono로 붙인다(`Ctrl+Enter`).
- **보조(기본 `.btn`):** `panel` 바탕, `fg` 글자. 올리거나 포커스하면 `sunk` 바탕, `muted` 테두리.
- **주(`.btn-primary`):** `accent` 채움. 안전한 주 동작(샌드박스 새로 고침이 급할 때, 설정 저장, 적용 결과 뒤의 다음 동작)에만.
- **잉크(`.btn-ink`):** `fg` 채움, `panel` 글자. 아직 미리보기가 없을 때 [실행].
- **파괴 확정(`.btn-danger`):** `err` 채움, `danger-fg` 글자. 확인 상자의 확정 단추 하나.
- **Hover / Focus:** 채운 단추는 자기 색 86% + `panel`. 누르면 `scale(0.97)`. 포커스는 2px `accent` 외곽선, 2px 띄움. 막힌 단추는 `aria-disabled`로 두어 포커스를 잃지 않고 50% 불투명.

### [원본에 적용…] (Apply CTA)
결정 칸의 넓은 잉크 단추. 높이 38px 이상, 600 14px, `fg` 채움. 올리면 밝기 1.1, 누르면 `scale(0.98)`. 조건이 안 맞으면 `sunk` 바탕·`muted` 글자·`ctl` 테두리로 바뀌지만 자리는 지킨다. 왼쪽에 보조 [미리보기 취소].

### Chips
- **Style:** 알약(99px), 600 12px, 1px `line` 테두리, `sunk` 바탕, `muted` 글자.
- **의미 변형:** ok(`ok-bg`/`ok`), warn(`warn-bg`/`warn`), err(`err-bg`/`err-ink`, 테두리 `err`), info(`sunk`/`fg`, 테두리 `ctl`). 문장 칩은 `fg` 채움에 `panel` 글자.

### 원인 꼬리표와 경로 알약
원인 트리 줄 앞의 작은 알약(1px 7px, 600 12px)과 오른쪽 칸 경로의 알약(1px 8px)은 같은 원인 색 짝을 쓴다: 직접 `sunk`/`k-direct`, FK `bg-fk`/`k-fk`, 트리거 `bg-trg`/`warn`, 설명 안 됨 `err-bg`/`err-ink`. 추론이면 테두리가 `currentColor` 파선이 된다. 문장과 "이 테이블"은 `fg` 채움. 알약 사이는 `tick` 색 화살표.

### Cards / Containers
- **Corner Style:** 12px(`--r-lg`).
- **Background:** `panel`, 1px `line` 테두리.
- **Shadow Strategy:** 없음(Elevation 참조).
- **Internal Padding:** 왼쪽 원인 머리 18px 20px 14px, 오른쪽 검토 18px, 결정 칸 16px. 오래된 `.card`(8px 모서리, 여백 6~8px `--gx`)는 2단계 컴포넌트가 아직 쓴다.

### Inputs / Fields
- **Style:** 13px mono, 여백 2px 8px, 최소 높이 26px, `panel` 바탕, 1px `ctl` 테두리, 8px 모서리.
- **Focus:** 2px `accent` 외곽선. 올리면 테두리 `muted`. 체크박스는 `accent-color`(값 확인 체크는 `ok`).

### Navigation
- **탭(`.tablist`):** 높이 36px, 500 13px, `muted` 글자, 배경 없음. 올리면 `fg` 글자와 `line` 색 밑줄이 가운데에서 펼쳐지고(`scaleX`), 고른 탭은 600 `fg` 글자와 2px `accent` 밑줄 하나로만 표시한다. 탭 옆 숫자는 12px mono `muted`.
- **메뉴 줄:** 48px 흰 띠(`--menu-*` 토큰, 테마를 따른다). 왼쪽 원본 → 샌드박스 이름과 기준 시각, 오른쪽 상태 점(초록·황색·빨강 작은 원)과 동작.

### 원인 트리 (Signature)
테이블당 한 줄의 고정 배치 표. 열은 원인과 테이블 | 비율 막대(6px, 원인 색, 등장 시 왼쪽부터 자람) | −삭제 | ≠수정 | +추가 | 확신도(26px 선 표본 + 글자) | 값 확인. 머리와 합계 줄은 `sunk`. 숫자는 오른쪽 정렬 14px mono, 0은 `·` 흐린 색. 삭제는 `del-fg`, 추가는 `add-fg`, 수정은 `fg`. 고른 줄은 `accent` 9% 바탕과 700 이름, 포커스는 안쪽 2px `accent` 외곽선. 위아래 화살표와 Enter로 고른다. 트리거 줄은 30px, 12px, 황색 번개와 `warn` "트리거" 글자. 표 아래 범례가 선 모양 문법을 그대로 보여 준다.

### 행 비교 (Signature)
원본 | 적용 후 두 칸. 표시 열(24px)에 `≠`, 열 이름 38%(1360 이하 44%). 바뀐 칸은 원본 쪽 흐린 글자와 취소선, 적용 후 쪽만 `k-fires` 14% 바탕과 700 글자. 삭제·추가 칸은 `del-bg`·`add-bg`, 없는 쪽은 빗금. 묶음 머리에는 연산 칩(삭제·추가·수정): 진한 연산 색(`del-mk`·`add-mk`·`chg-mk`) 바탕에 반전 잉크(`panel`) 글자, 알약 모양.

### 값 확인 진행과 결정 칸 (Signature)
추론으로 설명된 테이블마다 알약(높이 28px, 12px mono): 확인함은 `ok` 글자와 체크, 아직은 `k-fires` 파선 테두리와 `warn` 글자, 지금 고른 것은 2px `fg` 외곽선. 그 아래 접힌 조건 한 줄(10px 모서리 상자, 초록 체크 요약), "적용하면 원본 X에서 **n**행이 바뀝니다"(15px 600, 숫자 20px 750), [미리보기 취소] [원본에 적용…].

### 적용 확인 상자
네이티브 `<dialog>`, 폭 480px 이내, 12px 모서리, `ctl` 테두리, 모달 그림자. 제목 17px 700과 `err-ink` 경고 표시, 테이블별 건수 표, 원인 점검 목록(확인함 `ok`, 아직 `warn` 600), 원본 DB 이름 입력, 빨강 확정 단추. 열릴 때 `dr-pop` 250ms, 배경은 `dr-fade` 200ms.

### 알림 줄 (Banner)
글자는 늘 `fg`이고 아이콘과 테두리만 의미 색(err·warn·info·ok)이 된다. 7px 10px 여백, 8px 모서리, 13px.

## Do's and Don'ts

### Do:
- **Do** 새 색을 만들기 전에 `main.css`의 의미 토큰(`k-fk`, `k-fires`, `k-direct`, `err`, `ok`, 연산 색)을 쓴다. 밝은·어두운 값을 둘 다 정의한다.
- **Do** 확신도를 나타내는 모든 곳에 선 모양 문법(실선·파선·점선·이중선)을 함께 쓴다.
- **Do** 연산은 기호 − ≠ +를 숫자 앞에 붙이고, 수정 숫자는 중립 잉크(`fg`)로 쓴다.
- **Do** 의미 색 바탕 위 작은 글자는 `err-ink`·`warn`·`add-fg`·`del-fg` 같은 글자용 토큰으로 쓴다.
- **Do** 움직임은 상태 전환에만 `--m-in`(150ms)·`--m-out`(120ms)·`--m-press`(90ms)와 `--ease`로 걸고, `prefers-reduced-motion: no-preference` 안에 둔다.
- **Do** 상자는 12px(`--r-lg`), 단추·입력은 8px(`--r`), 꼬리표·알약은 99px로 맞춘다.
- **Do** 테이블·열·SQL·값은 JetBrains Mono, 설명은 Pretendard로 쓴다.

### Don't:
- **Don't** 빨강을 삭제·원본 확정·설명 안 됨·오류 밖에서 쓰지 않는다. [원본에 적용…] 자체도 빨강으로 칠하지 않는다.
- **Don't** 황색을 수정 연산이나 일반 강조에 쓰지 않는다. 황색은 트리거·추론 몫이다.
- **Don't** 화면에 붙어 있는 상자·카드·표에 그림자를 주지 않는다.
- **Don't** 줄그림 문자(├ └)로 트리를 그리지 않는다. 원인 레일은 선으로 그린다.
- **Don't** 큰 숫자 타일이나 장식용 강조 면을 만들지 않는다. 숫자는 문장과 표 안에서 굵게 말한다.
- **Don't** 옛 이름 별칭 토큰(`--bg-elev`, `--border`, `--radius`, `--fg-muted`, `--info`, `--cm-*` 등)을 새 코드에 쓰지 않는다. 옮기는 중인 별칭일 뿐 시스템이 아니다.
- **Don't** 외부 글꼴 CDN을 넣지 않는다. 글꼴은 npm으로 묶는다(CSP `font-src 'self'`).
