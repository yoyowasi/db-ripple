<script setup lang="ts">
// 오른쪽 칸의 원인 경로: 문장 → 원인 → 테이블 → … → 이 테이블. 원인은 갈래 색 알약(직접 회색 · FK 파랑 · 트리거 황색),
// 추론이면 파선 테두리와 "· 추론". 테이블을 여러 묶음이 바꿨으면 묶음마다 한 줄(같은 줄은 합치고 ×n으로 묶음 수를 붙인다).
// 둘째 경로부터는 첫 경로와 같은 앞부분을 "…"로 줄여 좁은 칸(420px)에서도 갈라지는 곳부터 보이게 한다(시안 A, 2026-12-09).
// 순서는 관측 순서일 뿐 실행 순서가 아니다.
import { computed } from 'vue'
import type { PreviewResult } from '../../api/types'
import { tablePathsCounted } from '../../lib/compare'
import type { PathItem } from '../../lib/compare'

const props = defineProps<{ preview: PreviewResult; table: string }>()
const raw = computed(() => tablePathsCounted(props.preview, props.table))

type Shown = PathItem | { type: 'gap'; text: string; title: string }
const same = (a: PathItem, b: PathItem) => a.type === b.type && a.text === b.text
/** 같은 테이블을 지나면 "이 테이블", 끝이 그 테이블로 다시 돌아오면 "다시 이 테이블" */
function relabel(items: PathItem[]): PathItem[] {
  const self = props.table.slice(props.table.lastIndexOf('.') + 1)
  let seenSelf = false
  return items.map((it) => {
    if (it.type !== 'table') return it
    if (it.here) return seenSelf ? { ...it, text: '다시 이 테이블' } : it
    if (it.text === self) {
      seenSelf = true
      return { ...it, text: '이 테이블' }
    }
    return it
  })
}
/** 앞 알약은 하나씩, 끝 두 개(마지막 원인 + 이 테이블)는 한 묶음 */
function groups(items: Shown[]): Shown[][] {
  if (items.length <= 2) return [items]
  return [...items.slice(0, -2).map((x) => [x]), items.slice(-2)]
}
const paths = computed(() =>
  raw.value.map((p, i) => {
    const items = relabel(p.items)
    if (i === 0) return { count: p.count, items: items as Shown[] }
    const first = raw.value[0].items
    let k = 0
    while (k < items.length - 1 && k < first.length && same(items[k], first[k])) k++
    // 갈라지는 자리의 테이블(같은 부분의 마지막 테이블)은 남겨 어디서 갈라졌는지 보이게 한다
    if (k > 0 && items[k - 1].type === 'table') k--
    // 둘 이상 겹칠 때만 줄인다(문장 하나만 같으면 줄일 게 없다)
    const shown: Shown[] = k >= 2 ? [{ type: 'gap', text: '…', title: '첫 경로와 같은 앞부분' }, ...items.slice(k)] : items
    return { count: p.count, items: shown }
  }),
)
</script>

<template>
  <div v-if="paths.length" class="paths">
    <ol v-for="(p, i) in paths" :key="i" class="path" :aria-label="`경로 ${i + 1}${p.count > 1 ? `, 발동 ${p.count}번` : ''}`">
      <!-- 끝의 원인 알약과 "이 테이블"(그리고 ×n)은 한 묶음으로 둬서 좁은 칸에서도 끝 알약만 다음 줄로 떨어지지 않게 한다 -->
      <li v-for="(g, j) in groups(p.items)" :key="j" :class="{ tail: g.length > 1 }">
        <template v-for="(it, m) in g" :key="m">
          <svg v-if="j || m" class="ar" viewBox="0 0 12 12" aria-hidden="true"><path d="M3 6h6M6.5 3.5 9 6 6.5 8.5" /></svg>
          <span v-if="it.type === 'link'" class="st" :class="[it.group, { inf: !it.certain }]" :title="it.title">
            {{ it.text }}<template v-if="!it.certain"> · {{ it.conf }}</template>
          </span>
          <span v-else-if="it.type === 'gap'" class="st gap" :title="it.title">{{ it.text }}</span>
          <span v-else-if="it.type === 'stmt'" class="st stmt" :title="it.title">{{ it.text }}</span>
          <span v-else class="st" :class="{ me: it.here }" :title="it.title">{{ it.text }}</span>
        </template>
        <span v-if="g.length > 1 && p.count > 1" class="times" aria-hidden="true">×{{ p.count }}</span>
      </li>
    </ol>
  </div>
</template>

<style scoped>
.paths {
  display: grid;
  gap: 6px;
}
.path {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px 0;
  margin: 0;
  padding: 0;
  list-style: none;
  font-size: 12px;
}
.path li {
  display: flex;
  align-items: center;
}
.path li.tail {
  flex-wrap: nowrap;
  white-space: nowrap;
}
.ar {
  flex: none;
  width: 12px;
  height: 12px;
  margin: 0 3px;
  fill: none;
  stroke: var(--tick);
  stroke-width: 2;
}
.st {
  padding: 1px 8px;
  border: 1px solid transparent;
  border-radius: 99px;
  background: var(--sunk);
  white-space: nowrap;
}
.st.stmt,
.st.me {
  background: var(--fg);
  color: var(--panel);
  font-weight: 600;
}
.st.direct {
  color: var(--k-direct);
}
.st.fk {
  background: var(--bg-fk);
  color: var(--k-fk);
}
.st.trigger {
  background: var(--bg-trg);
  color: var(--warn);
}
.st.unexplained {
  background: var(--err-bg);
  color: var(--err-ink);
}
.st.inf {
  border-style: dashed;
  border-color: currentColor;
}
.st.gap {
  color: var(--muted);
}
.times {
  margin-left: 6px;
  color: var(--muted);
  font: 600 12px var(--mono);
}
</style>
