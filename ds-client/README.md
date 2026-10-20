# ds-client

React application with TypeScript, Tailwind CSS, and Vite.

## Development

Requires Node.js 22.12+ or 24+.

```sh
npm install
npm run dev
```

Open the local URL printed by Vite (usually http://localhost:5173).

## Checks and production build

```sh
npm run lint
npm run build
npm run preview
```

Edit `src/App.tsx` to build the interface. Tailwind is configured through the
Vite plugin in `vite.config.ts` and imported in `src/index.css`.
