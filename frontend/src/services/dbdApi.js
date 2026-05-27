export const apiBase = import.meta.env.VITE_DBD_API_BASE || 'http://localhost:5001/api';

async function request(endpoint, params = {}) {
  const url = new URL(`${apiBase}/${endpoint}`);

  for (const [key, value] of Object.entries({ branch: 'live', ...params })) {
    if (value !== undefined && value !== null && value !== '') {
      url.searchParams.set(key, value);
    }
  }

  const response = await fetch(url);

  if (!response.ok) {
    throw new Error(`Request failed: ${response.status} ${response.statusText}`);
  }

  return response.json();
}

export function getCharacters(type = 'all') {
  return request('characters', { type });
}

export function getPerks() {
  return request('perks');
}