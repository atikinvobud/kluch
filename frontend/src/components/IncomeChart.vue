<script setup lang="ts">
import { use, init, type ECharts } from 'echarts/core'
import { BarChart } from 'echarts/charts'
import { AriaComponent, GridComponent, LegendComponent, TooltipComponent } from 'echarts/components'
import { CanvasRenderer } from 'echarts/renderers'
import { onMounted, onUnmounted, ref, watch } from 'vue'
import { money } from '../format'

use([BarChart, AriaComponent, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer])
const props = defineProps<{ values: { month: string; expected: number; received: number }[] }>()
const element = ref<HTMLElement>()
let chart: ECharts | undefined
let observer: ResizeObserver | undefined

function draw() {
  chart?.setOption({
    aria: { enabled: true },
    tooltip: { trigger: 'axis', valueFormatter: (value: unknown) => money(Number(value)) },
    legend: { top: 0 },
    grid: { top: 42, left: 16, right: 12, bottom: 12, containLabel: true },
    xAxis: {
      type: 'category',
      data: props.values.map(item => new Intl.DateTimeFormat('ru-RU', { month: 'short' }).format(new Date(item.month + 'T12:00:00'))),
      axisTick: { show: false }, axisLabel: { hideOverlap: true, color: '#625a54' },
    },
    yAxis: { type: 'value', axisLabel: { color: '#625a54' }, splitLine: { lineStyle: { color: '#e8dfd7' } } },
    series: [
      { name: 'Начислено', type: 'bar', data: props.values.map(item => item.expected), itemStyle: { color: '#91aac5', borderRadius: [3, 3, 0, 0] } },
      { name: 'Получено', type: 'bar', data: props.values.map(item => item.received), itemStyle: { color: '#112d60', borderRadius: [3, 3, 0, 0] } },
    ],
  })
}

onMounted(() => {
  if (!element.value) return
  chart = init(element.value)
  draw()
  observer = new ResizeObserver(() => chart?.resize())
  observer.observe(element.value)
})
watch(() => props.values, draw)
onUnmounted(() => { observer?.disconnect(); chart?.dispose() })
</script>

<template><div ref="element" class="chart" role="img" aria-label="Начисленная и полученная аренда по месяцам"></div></template>

