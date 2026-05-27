<script setup>
import { computed, onMounted, ref } from 'vue';
import { apiBase, getCharacters, getPerks } from './services/dbdApi';

const loading = ref(false);
const error = ref('');
const characters = ref([]);
const perks = ref([]);
const hasLoaded = ref(false);

const survivors = computed(() =>
  characters.value.filter((character) => character.role === 'EPlayerRole::VE_Camper')
);

const killers = computed(() =>
  characters.value.filter((character) => character.role === 'EPlayerRole::VE_Slasher')
);

function toList(data) {
  if (Array.isArray(data)) {
    return data;
  }

  return Object.values(data || {});
}

async function loadWikiData() {
  loading.value = true;
  error.value = '';

  try {
    const [characterData, perkData] = await Promise.all([
      getCharacters(),
      getPerks(),
    ]);

    characters.value = toList(characterData);
    perks.value = toList(perkData);
    hasLoaded.value = true;
  } catch (requestError) {
    error.value = requestError.message;
  } finally {
    loading.value = false;
  }
}

onMounted(loadWikiData);
</script>

<template>
  <main>
    <h1>Dead By Daylight Wiki</h1>
    <section>
      <h2>Survivors ({{ survivors.length }})</h2>
      <p v-if="hasLoaded && survivors.length === 0">No survivors returned.</p>
      <ul>
        <li v-for="survivor in survivors" :key="survivor.id || survivor.displayName">
          <img
            v-if="survivor.iconUrl"
            :src="survivor.iconUrl"
            :alt="survivor.displayName || survivor.name || survivor.id"
            width="64"
            height="64"
          >
          {{ survivor.displayName || survivor.name || survivor.id }}
        </li>
      </ul>
    </section>

    <section>
      <h2>Killers ({{ killers.length }})</h2>
      <p v-if="hasLoaded && killers.length === 0">No killers returned.</p>
      <ul>
        <li v-for="killer in killers" :key="killer.id || killer.displayName">
          <img
            v-if="killer.iconUrl"
            :src="killer.iconUrl"
            :alt="killer.displayName || killer.name || killer.id"
            width="64"
            height="64"
          >
          {{ killer.displayName || killer.name || killer.id }}
        </li>
      </ul>
    </section>

    <section>
      <h2>Perks ({{ perks.length }})</h2>
      <p v-if="hasLoaded && perks.length === 0">No perks returned.</p>
      <ul>
        <li v-for="perk in perks" :key="perk.id || perk.displayName">
          <img
            v-if="perk.iconUrl"
            :src="perk.iconUrl"
            :alt="perk.displayName || perk.name || perk.id"
            width="64"
            height="64"
          >
          {{ perk.displayName || perk.name || perk.id }}
        </li>
      </ul>
    </section>
  </main>
</template>
