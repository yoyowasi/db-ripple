<script setup lang="ts">
// D안 테이블 단위 원인 트리: 테이블당 한 줄(순변경, 열 합 = 합계), 들여쓰기는 원인 관계(문장 → 직접·FK → 트리거 → 테이블).
// 2026-12-09 시안 A(docs/mockups/r4/a-review.html): 줄그림 문자(└─ └┄) 대신 선으로 그린 원인 레일(실선 확실 · 파선 추론,
// 색 = 원인 갈래), 추론 줄의 "값 확인" 열, 경로는 오른쪽 칸(PathLine)이 보이므로 줄 안 펼침은 없앴다.
// 같은 층 줄은 이름순(순서가 실행 순서처럼 보이지 않게). 줄을 고르면(클릭·Enter, 위아래 화살표) 오른쪽 칸이 그 테이블을 보인다.
import { computed, nextTick, ref } from 'vue'
import type { PreviewResult } from '../../api/types'
import { tableTree } from '../../lib/compare'
import type { CauseGroup, ConfLevel, TableTreeItem } from '../../lib/compare'
import { formatCount } from '../../lib/format'
import { netTotals } from '../../lib/summary'

const props = defineProps<{
  preview: PreviewResult
  selected: string | null
  /** 값을 확인했다고 표시한 테이블(추론 줄만 의미가 있다) */
  reviewed: ReadonlySet<string>
}>()
const emit = defineEmits<{ select: [table: string] }>()

const tree = computed(() => tableTree(props.preview))
const totals = computed(() => netTotals(props.preview.netSummary))
const zeroAll = computed(() => props.preview.firings.filter((f) => f.rowCount === 0).length)
type TItem = Extract<TableTreeItem, { kind: 'table' }>
const tables = computed(() => tree.value.items.filter((x): x is TItem => x.kind === 'table'))

const CONF_TEXT: Record<ConfLevel, string> = { certain: '확실', inferred: '추론', mixed: '확실·추론', ambiguous: '모호', unexplained: '설명 안 됨' }
const n = formatCount

/** 추론·모호·설명 안 됨이 섞인 줄은 적용 전에 값을 볼 대상이다. */
const needsReview = (it: TItem) => it.row.conf !== 'certain'

const body = ref<HTMLElement | null>(null)
const focusT = computed(() => {
  const ts = tables.value.map((x) => x.key)
  return props.selected && ts.includes(props.selected) ? props.selected : (ts[0] ?? null)
})
function onKey(e: KeyboardEvent, t: string): void {
  const list = tables.value
  const i = list.findIndex((x) => x.key === t)
  let next: number | null = null
  if (e.key === 'ArrowDown') next = Math.min(list.length - 1, i + 1)
  else if (e.key === 'ArrowUp') next = Math.max(0, i - 1)
  else if (e.key === 'Home') next = 0
  else if (e.key === 'End') next = list.length - 1
  else if (e.key === 'Enter' || e.key === ' ') {
    e.preventDefault()
    emit('select', t)
    return
  }
  if (next === null) return
  e.preventDefault()
  const nt = list[next].key
  emit('select', nt)
  void nextTick(() => body.value?.querySelector<HTMLElement>(`tr[data-t="${CSS.escape(nt)}"]`)?.focus())
}

// ---- 원인 레일 ----
const W = 18
const GROUP_COLOR: Record<CauseGroup, string> = { direct: 'var(--k-direct)', fk: 'var(--k-fk)', trigger: 'var(--k-fires)', unexplained: 'var(--err)' }
interface Seg {
  x: number
  c: string
  dash: boolean
  elbow: boolean
}
function lineOf(it: TableTreeItem): { c: string; dash: boolean } {
  if (it.kind === 'trigger') return { c: GROUP_COLOR.trigger, dash: it.observed === false }
  if (it.kind === 'table') return { c: GROUP_COLOR[it.group], dash: it.row.conf !== 'certain' }
  return { c: 'var(--fg)', dash: false }
}
/** 줄마다 레일 조각: 위 줄에서 내려와 이 줄로 꺾는 선(elbow)과, 아래 형제로 이어지는 세로선. */
const rails = computed<Seg[][]>(() => {
  const items = tree.value.items
  return items.map((it, i) => {
    const l = it.level
    if (!l) return []
    const nextAt = (k: number): TableTreeItem | null => {
      for (let j = i + 1; j < items.length; j++) {
        if (items[j].level < k) return null
        if (items[j].level === k) return items[j]
      }
      return null
    }
    const out: Seg[] = []
    for (let k = 1; k <= l; k++) {
      const x = (k - 1) * W + 8
      const sib = nextAt(k)
      if (sib) out.push({ x, ...lineOf(sib), elbow: false })
      if (k === l) out.push({ x, ...lineOf(it), elbow: true })
    }
    return out
  })
})

/** 행 수 막대: 가장 큰 테이블 = 100%. 색은 원인 갈래(빨강은 삭제·파괴 동작에만 쓰므로 직접은 회색, 진단 F13). */
const maxTotal = computed(() => Math.max(1, ...tables.value.map((x) => x.row.total)))
const barW = (it: TItem) => `${Math.max(4, (it.row.total / maxTotal.value) * 100)}%`

/** 꼬리표: 여러 발동이 바꾼 테이블. 겹친 행이 있을 때만 "같은 행"이라 하고, 서로 다른 경로 수를 함께 쓴다(진단 F10·F11). */
function multiText(it: TItem): string {
  const firings = it.others + 1
  const head = it.row.firingRows > it.row.total ? `같은 행 ${n(firings)}번` : `발동 ${n(firings)}번`
  return `${head} · 경로 ${n(it.paths)}`
}
/** 화면 읽기용 원인: 들여쓰기·레일은 aria-hidden이라 줄 이름에 원인을 넣는다(진단 F17). */
function causeSr(it: TItem): string {
  if (it.via) return `원인: 트리거 ${it.via}, ${CONF_TEXT[it.row.conf]}. `
  if (it.cause) return `원인: ${it.cause.text}, ${CONF_TEXT[it.row.conf]}. `
  return ''
}
const split = (t: string) => {
  const i = t.lastIndexOf('.')
  return i < 0 ? { schema: '', name: t } : { schema: t.slice(0, i), name: t.slice(i + 1) }
}
</script>

<template>
  <div class="ct">
    <table class="grid" role="treegrid" aria-label="테이블 단위 원인 트리. 위아래 화살표로 옮기고 Enter로 고릅니다">
      <colgroup>
        <col />
        <col class="c-bar" />
        <col class="c-n" />
        <col class="c-n" />
        <col class="c-n" />
        <col class="c-conf" />
        <col class="c-rev" />
      </colgroup>
      <thead>
        <tr>
          <th scope="col">원인과 테이블</th>
          <th scope="col"><span class="sr-only">행 수 막대</span></th>
          <th scope="col" class="n"><span aria-hidden="true">−</span>삭제</th>
          <th scope="col" class="n"><span aria-hidden="true">≠</span>수정</th>
          <th scope="col" class="n"><span aria-hidden="true">+</span>추가</th>
          <th scope="col">확신도</th>
          <th scope="col">값 확인</th>
        </tr>
      </thead>
      <tbody ref="body">
        <tr class="total">
          <th scope="row" colspan="2">합계 <span class="tcount">· {{ n(totals.tables) }}개 테이블 · 순변경</span></th>
          <td class="n" :class="totals.deleted ? 'v-del' : 'zero'">{{ totals.deleted ? `−${n(totals.deleted)}` : '·' }}</td>
          <td class="n" :class="totals.updated ? 'v-chg' : 'zero'">{{ totals.updated ? `≠${n(totals.updated)}` : '·' }}</td>
          <td class="n" :class="totals.inserted ? 'v-add' : 'zero'">{{ totals.inserted ? `+${n(totals.inserted)}` : '·' }}</td>
          <td class="tmeta" colspan="2">{{ n(totals.total) }}행</td>
        </tr>

        <template v-for="(it, i) in tree.items" :key="it.key">
          <tr v-if="it.kind === 'stmt'" class="stmt" :aria-level="1">
            <td colspan="7">
              <span class="chip">{{ it.title }}</span>
              <span class="mono">{{ it.text }}</span>
            </td>
          </tr>

          <tr v-else-if="it.kind === 'trigger'" class="trg" :class="{ noobs: it.observed === false }" :aria-level="it.level + 1">
            <td colspan="7">
              <span class="tn">
                <span class="rail" :style="{ width: `${it.level * W}px` }" aria-hidden="true">
                  <i v-for="(g, k) in rails[i]" :key="k" :class="{ el: g.elbow, dash: g.dash }" :style="{ left: `${g.x}px`, '--c': g.c }"></i>
                </span>
                <svg class="bolt" viewBox="0 0 12 14" aria-hidden="true"><path d="M7 1L2 8h3.5L4.5 13 10 6H6.5z" /></svg>
                <span class="tg">트리거</span>
                <span class="mono nmt" :title="it.name">{{ it.name }}</span>
                <span v-if="it.observed === true" class="tag">관측됨</span>
                <span v-else-if="it.observed === false" class="tag dash" title="정적 분석상 불렸을 수 있으나 감사 로그에 흔적이 없습니다">관측 안 됨</span>
                <span class="zn">
                  <template v-if="it.selfRows">이 테이블의 같은 행을 다시 {{ n(it.selfRows) }}행 수정</template>
                  <template v-else-if="it.noRows">변경 없음</template>
                  <template v-if="it.zero"> · 0행 쓰기 {{ n(it.zero) }}건</template>
                </span>
              </span>
            </td>
          </tr>

          <tr
            v-else
            class="item"
            :data-t="it.key"
            :aria-level="it.level + 1"
            :aria-selected="selected === it.key"
            :tabindex="it.key === focusT ? 0 : -1"
            @click="emit('select', it.key)"
            @keydown="onKey($event, it.key)"
          >
            <th scope="row">
              <span class="tn">
                <span class="rail" :style="{ width: `${it.level * W}px` }" aria-hidden="true">
                  <i v-for="(g, k) in rails[i]" :key="k" :class="{ el: g.elbow, dash: g.dash }" :style="{ left: `${g.x}px`, '--c': g.c }"></i>
                </span>
                <span class="sr-only">{{ causeSr(it) }}</span>
                <span v-if="it.cause" class="why" :class="it.group" :title="it.cause.title" aria-hidden="true">{{ it.cause.text }}</span>
                <span class="nm" :title="it.key"><span class="sc">{{ split(it.key).schema }}.</span>{{ split(it.key).name }}</span>
                <span v-if="it.others" class="tag" title="이 테이블을 바꾼 발동과 서로 다른 경로 수. 경로는 오른쪽 칸에 모두 나옵니다">{{ multiText(it) }}</span>
                <span v-if="it.row.keysOnly" class="tag">키만</span>
              </span>
            </th>
            <td class="barc" aria-hidden="true">
              <span v-if="it.row.total" class="trk"><i :style="{ width: barW(it), '--c': GROUP_COLOR[it.group] }"></i></span>
            </td>
            <td class="n" :class="it.row.deleted ? 'v-del' : 'zero'">{{ it.row.deleted ? `−${n(it.row.deleted)}` : '·' }}</td>
            <td class="n" :class="it.row.updated ? 'v-chg' : 'zero'">{{ it.row.updated ? `≠${n(it.row.updated)}` : '·' }}</td>
            <td class="n" :class="it.row.inserted ? 'v-add' : 'zero'">{{ it.row.inserted ? `+${n(it.row.inserted)}` : '·' }}</td>
            <td class="conf" :class="it.row.conf">
              <svg viewBox="0 0 26 8" aria-hidden="true">
                <line x1="0" :y1="it.row.conf === 'unexplained' ? 2.5 : 4" x2="26" :y2="it.row.conf === 'unexplained' ? 2.5 : 4" />
                <line v-if="it.row.conf === 'unexplained'" x1="0" y1="6" x2="26" y2="6" />
              </svg>
              {{ CONF_TEXT[it.row.conf] }}
            </td>
            <td class="rev">
              <span v-if="!needsReview(it)" class="muted">필요 없음</span>
              <span v-else-if="reviewed.has(it.key)" class="rv yes">
                <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M3.5 8.5 6.5 11.5 12.5 4.5" /></svg>값 봄
              </span>
              <span v-else class="rv no">
                <svg viewBox="0 0 16 16" aria-hidden="true"><circle cx="8" cy="8" r="4.6" /></svg>아직
              </span>
            </td>
          </tr>
        </template>

        <tr v-if="tree.zeroElsewhere || tree.triggersElsewhere.length" class="foot">
          <td colspan="7">
            그 밖에
            <template v-if="tree.zeroElsewhere">0행 쓰기 {{ n(tree.zeroElsewhere) }}건</template>
            <template v-if="tree.zeroElsewhere && tree.triggersElsewhere.length"> · </template>
            <template v-if="tree.triggersElsewhere.length">
              행을 바꾸지 않은 발동이 부른 트리거 <span class="mono">{{ tree.triggersElsewhere.join(', ') }}</span>
            </template>
            <span class="muted"> (전체 0행 쓰기 {{ n(zeroAll) }}건은 [발동 묶음]·[전파 그래프]에서)</span>
          </td>
        </tr>
      </tbody>
    </table>
    <p class="legend">
      <span>들여쓰기 = 원인</span>
      <span class="lg"><svg viewBox="0 0 24 6" aria-hidden="true"><line x1="0" y1="3" x2="24" y2="3" /></svg>확실</span>
      <span class="lg inf"><svg viewBox="0 0 24 6" aria-hidden="true"><line x1="0" y1="3" x2="24" y2="3" /></svg>추론</span>
      <span class="lg amb"><svg viewBox="0 0 24 6" aria-hidden="true"><line x1="1" y1="3" x2="23" y2="3" /></svg>모호</span>
      <span class="lg unx"><svg viewBox="0 0 24 6" aria-hidden="true"><line x1="0" y1="1.5" x2="24" y2="1.5" /><line x1="0" y1="4.5" x2="24" y2="4.5" /></svg>설명 안 됨</span>
      <span>· 선 색 = 원인(직접 회색 · FK 파랑 · 트리거 황색) · 위아래 순서는 실행 순서가 아닙니다</span>
    </p>
  </div>
</template>

<style scoped>
.ct {
  overflow: auto;
  overscroll-behavior: contain;
}
.grid {
  width: 100%;
  border-collapse: collapse;
  table-layout: fixed;
}
.c-n {
  width: 92px;
}
.c-conf {
  width: 104px;
}
.c-bar {
  width: 88px;
}
.c-rev {
  width: 92px;
}
@media (max-width: 1360px) {
  .c-bar {
    width: 56px;
  }
  .c-n {
    width: 88px;
  }
  .c-rev {
    width: 80px;
  }
}
@media (min-width: 1680px) {
  .c-bar {
    width: 120px;
  }
  .c-n {
    width: 100px;
  }
  .c-conf {
    width: 116px;
  }
  .c-rev {
    width: 104px;
  }
}
.barc .trk {
  display: block;
  border-radius: 99px;
  background: var(--line);
}
.barc i {
  display: block;
  height: 6px;
  border-radius: 99px;
  background: var(--c);
  transform-origin: left;
}
@media (prefers-reduced-motion: no-preference) {
  .barc i {
    animation: tt-grow 0.25s var(--ease) both;
  }
}
@keyframes tt-grow {
  from {
    transform: scaleX(0);
  }
}
.grid th,
.grid td {
  height: 36px;
  padding: 0 12px;
  border-bottom: 1px solid var(--line);
  text-align: left;
  font-weight: 400;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.grid th.n,
.grid td.n {
  padding: 0 8px;
}
.grid thead th {
  position: sticky;
  top: 0;
  z-index: 1;
  height: 32px;
  background: var(--sunk);
  color: var(--muted);
  font-size: 12px;
  font-weight: 600;
}
.grid .n {
  text-align: right;
  font: 14px var(--mono);
  font-variant-numeric: tabular-nums;
}
.grid thead .n {
  font: 600 12px var(--ui);
}
.total th,
.total td {
  height: 42px;
  background: var(--sunk);
  border-bottom: 0;
  font-size: 15px;
  font-weight: 700;
}
.total .n {
  font-size: 16px;
  font-weight: 700;
}
/* 숫자 칸의 좁은 폭 조정은 위 기본 규칙(.grid td.n · .total .n)보다 뒤에 둬야 덮이지 않는다.
   1680px 미만에서도 6자리 합계(−150,000, 16px 굵게 약 77px)가 말줄임되지 않게 패딩을 줄인다. */
@media (max-width: 1679px) {
  .grid th.n,
  .grid td.n {
    padding: 0 6px;
  }
}
@media (max-width: 1360px) {
  .total .n {
    font-size: 14px;
  }
}
.tcount {
  margin-left: 4px;
  color: var(--muted);
  font-weight: 500;
}
.total .tmeta {
  color: var(--muted);
  font-size: 12px;
  font-weight: 400;
}
.legend {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 14px;
  align-items: center;
  margin: 0;
  padding: 10px 12px 12px;
  color: var(--muted);
  font-size: 12px;
}
.lg {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}
.lg svg {
  width: 24px;
  height: 6px;
  overflow: visible;
}
.lg line {
  stroke: var(--fg);
  stroke-width: 2;
}
.lg.inf line {
  stroke: var(--muted);
  stroke-dasharray: 5 3;
}
.lg.amb line {
  stroke: var(--muted);
  stroke-dasharray: 1.5 3;
  stroke-linecap: round;
}
.lg.unx line {
  stroke: var(--muted);
  stroke-width: 1.5;
}
.stmt td {
  height: 34px;
  font-size: 13px;
}
.chip {
  display: inline-block;
  margin-right: 8px;
  padding: 0 9px;
  border-radius: 99px;
  background: var(--fg);
  color: var(--panel);
  font: 600 12px / 1.6 var(--ui);
}
/* 줄 안 배치: 레일 · 원인 · 이름 · 꼬리표 */
.tn {
  display: flex;
  align-items: center;
  gap: 8px;
  min-width: 0;
  height: 100%;
}
.grid th:first-child,
.grid .trg td,
.grid .stmt td {
  padding-left: 6px;
}
.rail {
  position: relative;
  flex: none;
  align-self: stretch;
}
.rail i {
  position: absolute;
  top: 0;
  bottom: 0;
  width: 0;
  border-left: 1.5px solid var(--c);
}
.rail i.el {
  bottom: 50%;
  width: 9px;
  border-bottom: 1.5px solid var(--c);
  border-bottom-left-radius: 5px;
}
.rail i.dash {
  border-left-style: dashed;
}
.rail i.el.dash {
  border-bottom-style: dashed;
}
.why {
  flex: none;
  padding: 1px 7px;
  border-radius: 99px;
  background: var(--sunk);
  color: var(--k-direct);
  font-size: 12px;
  font-weight: 600;
}
.why.fk {
  background: var(--bg-fk);
  color: var(--k-fk);
}
.why.unexplained {
  background: var(--err-bg);
  color: var(--err-ink);
}
.nm {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  font-weight: 600;
}
.nm .sc {
  color: var(--muted);
  font-weight: 400;
}
.tag {
  flex: none;
  display: inline-block;
  padding: 0 7px;
  border: 1px solid var(--ctl);
  border-radius: 99px;
  background: none;
  color: var(--muted);
  font: 500 12px / 1.6 var(--ui);
}
.tag.dash {
  border-style: dashed;
}
.trg td {
  height: 30px;
  font-size: 12px;
  color: var(--muted);
}
.trg .nmt {
  color: var(--fg);
}
.trg.noobs .nmt {
  color: var(--muted);
  font-style: italic;
}
.bolt {
  flex: none;
  width: 10px;
  height: 12px;
  fill: var(--k-fires);
}
.tg {
  color: var(--warn);
  font-weight: 600;
}
.zn {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
}
.item {
  cursor: pointer;
}
.item:hover > * {
  background: var(--sunk);
}
.item[aria-selected='true'] > * {
  background: color-mix(in srgb, var(--accent) 9%, var(--panel));
}
.item[aria-selected='true'] .nm {
  font-weight: 700;
}
.item:focus-visible {
  outline: 2px solid var(--accent);
  outline-offset: -2px;
}
.v-del {
  color: var(--del-fg);
  font-weight: 700;
}
/* 수정은 중립 잉크(황색은 트리거·추론 몫, 진단 F13) */
.v-chg {
  color: var(--fg);
  font-weight: 700;
}
.v-add {
  color: var(--add-fg);
  font-weight: 700;
}
.zero {
  color: var(--muted);
}
.conf {
  font-size: 13px;
}
.conf svg {
  width: 26px;
  height: 8px;
  margin-right: 6px;
  vertical-align: middle;
  overflow: visible;
}
.conf line {
  stroke: var(--fg);
  stroke-width: 2;
}
.conf.inferred,
.conf.mixed,
.conf.ambiguous,
.conf.unexplained {
  color: var(--muted);
}
.conf.inferred line {
  stroke: var(--muted);
  stroke-dasharray: 4 3;
}
.conf.ambiguous line {
  stroke: var(--muted);
  stroke-dasharray: 1.5 3;
  stroke-linecap: round;
}
.conf.unexplained line {
  stroke: var(--muted);
  stroke-width: 1.5;
}
.conf.mixed line {
  stroke: var(--muted);
  stroke-dasharray: 10 3 3 3;
}
.rev {
  font-size: 12px;
}
.rv {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  font-weight: 600;
}
.rv svg {
  width: 14px;
  height: 14px;
  fill: none;
  stroke: currentColor;
  stroke-width: 1.8;
  stroke-linecap: round;
  stroke-linejoin: round;
}
.rv.yes {
  color: var(--ok);
}
.rv.no {
  color: var(--warn);
}
.foot td {
  height: auto;
  padding: 8px 12px;
  color: var(--muted);
  font-size: 12px;
  white-space: normal;
}
</style>
