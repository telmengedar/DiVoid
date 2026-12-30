import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react-swc';
import tailwindcss from '@tailwindcss/vite';
import path from 'path';
import { contentSecurityPolicyPlugin } from './src/build/contentSecurityPolicy';

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, __dirname, 'VITE_');
  const addresses = { apiBaseUrl: env.VITE_API_BASE_URL, authority: env.VITE_KEYCLOAK_AUTHORITY };

  return {
    plugins: [react(), tailwindcss(), contentSecurityPolicyPlugin(addresses)],
    resolve: {
      alias: {
        '@': path.resolve(__dirname, './src'),
      },
    },
    server: {
      // Port 3000 matches the registered Keycloak callback URL (http://localhost:3000/callback)
      // and the CORS allowlist in the backend (PR #34).
      port: 3000,
    },
  };
});
