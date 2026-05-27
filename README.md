# Dead By Daylight Wiki

Minimal Vue starter for a Dead By Daylight wiki with separated frontend and backend folders.

## Setup

Install dependencies from the project root:

```sh
npm install
```

Start the backend in one terminal:

```sh
npm run dev:backend
```

Start the frontend in another terminal:

```sh
npm run dev:frontend
```

The frontend calls the backend by default:

```txt
http://localhost:5001/api
```

## Data Source

The backend is set up for a Techial DBD-Database compatible API. That project documents these upstream routes:

```txt
/API/V1/survivors
/API/V1/killers
/API/V1/survivor_perks
/API/V1/killer_perks
```

Configure a live upstream by setting `TECHIAL_API_BASE` before starting the backend:

```sh
export TECHIAL_API_BASE="https://your-techial-compatible-api.example.com"
npm run dev:backend
```

If `TECHIAL_API_BASE` is not set, or if the upstream request fails, the backend falls back to local JSON in:

```txt
backend/data
```

Check which source the backend is using:

```sh
curl http://localhost:5001/api/status
```

## Project Layout

```txt
frontend/  Vue app
backend/   .NET backend proxy plus local fallback data
```

Build checks:

```sh
npm run build
npm run build:backend
```
