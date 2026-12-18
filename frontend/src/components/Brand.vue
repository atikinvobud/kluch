<template>
  <span class="brand">
    <span class="brand-mark" aria-hidden="true"><i v-for="line in 8" :key="line" :style="{ transform: 'rotate(' + line * 22.5 + 'deg)' }" /></span>
    <span>Ключник</span>
  </span>
</template>
