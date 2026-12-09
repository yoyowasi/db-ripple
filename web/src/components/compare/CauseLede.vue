<script setup lang="ts">
// 결과 맨 위 원인 문장(시안 A, 2026-12-09): "이 UPDATE는 4개 테이블에서 4행을 바꿉니다. 문장이 직접 바꾸는 건 1행이고, 나머지 3행은 …"
// 화면에서 가장 큰 글자가 "얼마나"(적용 상자 숫자)가 아니라 "왜"가 되게 한다(진단 F23).
// 숫자는 모두 순변경이라 원인 갈래의 합 = 합계 = 트리 합계 줄(발동 기준 숫자는 [발동 묶음]에서만, 진단 F3·F4). 옛 FlowSteps(발동 기준 칩)를 대신한다.
import { computed } from 'vue'
import type { PreviewResult } from '../../api/types'
import { causeMix, tableTree } from '../../lib/compare'
import type { CauseGroup, CauseMixPart, ConfLevel } from '../../lib/compare'
import { formatCount } from '../../lib/format'
import { netTotals } from '../../lib/summary'

const props = defineProps<{ preview: PreviewResult }>()
const n = formatCount

const totals = computed(() => netTotals(props.preview.netSummary))
const mix = computed(() => causeMix(tableTree(props.preview), props.preview))

const CONF_TEXT: Record<ConfLevel, string> = { certain: '확실', inferred: '추론', mixed: '확실·추론', ambiguous: '모호', unexplained: '설명 안 됨' }
const GROUP_LABEL: Record<CauseGroup, string> = { direct: '직접', fk: 'FK 연쇄', trigger: '트리거', unexplained: '설명 안 됨' }
const GROUP_COLOR: Record<CauseGroup, string> = { direct: 'var(--k-direct)', fk: 'var(--k-fk)', trigger: 'var(--k-fires)', unexplained: 'var(--err)' }

/** 문장 주어: 문장 하나면 그 종류, 여럿이면 배치. EXEC는 프로시저 호출. */
const subject = computed(() => {
  const st = props.preview.statements
  if (st.length !== 1) return `이 배치(문장 ${n(st.length)}개)는`
  return st[0].kind === 'EXEC' ? '이 프로시저 호출은' : `이 ${st[0].kind}는`
})
/** 직접 쓰기의 주체: 프로시저 호출이면 프로시저 본문이 쓴다(PROC_DIRECT) */
const actor = computed(() => (props.preview.statements.length === 1 && props.preview.statements[0].kind === 'EXEC' ? '프로시저가' : '문장이'))
/** 동사: 삭제만이면 "지웁니다", 추가만이면 "추가합니다", 그 밖에는 "바꿉니다" */
const verb = computed(() => {
  const t = totals.value
  if (t.deleted === t.total) return { main: '지웁니다', rel: '지우는', past: '지운' }
  if (t.inserted === t.total) return { main: '추가합니다', rel: '추가하는', past: '추가한' }
  return { main: '바꿉니다', rel: '바꾸는', past: '바꾼' }
})
/** 원인 갈래의 주어 구. 이름 뒤 조사를 고르지 않도록 이름은 괄호에 넣는다: "트리거(Sales.iduSalesOrderDetail)가" */
function who(g: CauseMixPart): string {
  if (g.group === 'fk') return 'FK 연쇄가'
  if (g.group === 'trigger') return g.triggers.length === 1 ? `트리거(${g.triggers[0]})가` : `트리거 ${n(g.triggers.length)}개가`
  if (g.group === 'direct') return `${actor.value} 직접`
  return '원인을 찾지 못한 변경이'
}

/** 문장 조각: 강조할 숫자·이름을 나눠 템플릿에서 굵게 그린다. */
type Piece = { t: string; b?: boolean; mono?: boolean }
const sentence = computed<Piece[]>(() => {
  const t = totals.value
  if (t.total === 0) return [{ t: '바뀌는 행이 없습니다.' }]
  const out: Piece[] = [{ t: `${subject.value} ` }, { t: `${n(t.tables)}개 테이블`, b: true }, { t: '에서 ' }, { t: `${n(t.total)}행`, b: true }, { t: `을 ${verb.value.main}.` }]
  const parts = mix.value
  const direct = parts.find((g) => g.group === 'direct')
  const others = parts.filter((g) => g.group !== 'direct')
  const otherRows = others.reduce((a, g) => a + g.rows, 0)
  if (!others.length) {
    out.push({ t: ` 모두 ${actor.value} 직접 ${verb.value.past} 행입니다.` })
    return out
  }
  if (direct) out.push({ t: ` ${actor.value} 직접 ${verb.value.rel} 건 ` }, { t: `${n(direct.rows)}행`, b: true }, { t: '이고, 나머지 ' }, { t: `${n(otherRows)}행`, b: true }, { t: '은 ' })
  else out.push({ t: ' ' })
  if (others.length === 1) {
    const g = others[0]
    out.push({ t: who(g), mono: g.group === 'trigger' && g.triggers.length === 1 })
    out.push({ t: g.conf === 'certain' ? ` ${verb.value.main}. 모두 확실합니다.` : ` ${verb.value.past} 것으로 추론했습니다.` })
    return out
  }
  others.forEach((g, i) => {
    out.push({ t: who(g), mono: g.group === 'trigger' && g.triggers.length === 1 }, { t: ' ' }, { t: `${n(g.rows)}행`, b: true }, { t: i < others.length - 1 ? ', ' : '' })
  })
  const unsure = others.filter((g) => g.conf !== 'certain').reduce((a, g) => a + g.rows, 0)
  out.push({ t: `을 ${verb.value.main}.` })
  out.push({ t: unsure ? ` 그중 ${n(unsure)}행은 추론입니다.` : ' 모두 확실합니다.' })
  return out
})

const ops = computed(() => {
  const t = totals.value
  return [t.deleted && `삭제 ${n(t.deleted)}`, t.updated && `수정 ${n(t.updated)}`, t.inserted && `추가 ${n(t.inserted)}`].filter(Boolean).join(' · ')
})
</script>

<template>
  <div class="lede">
    <h3 class="say">
      <template v-for="(p, i) in sentence" :key="i"><b v-if="p.b">{{ p.t }}</b><span v-else-if="p.mono" class="nmx">{{ p.t }}</span><template v-else>{{ p.t }}</template></template>
    </h3>
    <p v-if="totals.total" class="mix">
      <template v-for="(g, i) in mix" :key="g.group">
        <span v-if="i" aria-hidden="true">+</span>
        <span class="seg">
          <span class="sw" :class="{ inf: g.conf !== 'certain' }" :style="{ '--c': GROUP_COLOR[g.group] }" aria-hidden="true"></span>
          {{ GROUP_LABEL[g.group] }} <b>{{ n(g.rows) }}행</b> {{ CONF_TEXT[g.conf] }}
        </span>
      </template>
      <span aria-hidden="true">=</span>
      <span class="sum"><b>{{ n(totals.total) }}행</b> ({{ ops }})</span>
      <span class="stack" aria-hidden="true">
        <i v-for="g in mix" :key="g.group" :class="{ inf: g.conf !== 'certain' }" :style="{ flex: g.rows, '--c': GROUP_COLOR[g.group] }"></i>
      </span>
    </p>
  </div>
</template>

<style scoped>
.lede {
  display: grid;
  gap: 8px;
}
.say {
  max-width: 46em;
  /* 한국어 단어가 가운데서 끊기지 않게(긴 식별자만 어디서든 꺾는다) */
  word-break: keep-all;
  overflow-wrap: anywhere;
  color: var(--fg);
  font: 600 20px / 1.45 var(--ui);
  letter-spacing: -0.012em;
  text-wrap: balance;
}
.say b {
  font-weight: 750;
}
.nmx {
  font: 600 0.86em var(--mono);
}
.mix {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px 12px;
  margin: 0;
  color: var(--muted);
  font-size: 13px;
}
.seg {
  display: inline-flex;
  align-items: center;
  gap: 6px;
}
.mix b {
  color: var(--fg);
  font-weight: 650;
}
.sw {
  flex: none;
  width: 18px;
  border-top: 2px solid var(--c);
}
.sw.inf {
  border-top-style: dashed;
}
.sum {
  color: var(--fg);
}
/* 원인 갈래 비율 막대: 직접 회색 · FK 파랑 · 트리거 황색, 추론은 옅게 */
.stack {
  display: flex;
  gap: 2px;
  width: 200px;
  height: 6px;
  overflow: hidden;
  border-radius: 99px;
  background: var(--sunk);
}
.stack i {
  display: block;
  height: 100%;
  background: var(--c);
}
.stack i.inf {
  background: repeating-linear-gradient(90deg, var(--c) 0 5px, color-mix(in srgb, var(--c) 45%, transparent) 5px 8px);
}
@media (max-width: 1360px) {
  .say {
    font-size: 18px;
  }
}
</style>
