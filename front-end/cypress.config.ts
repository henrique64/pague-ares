import { defineConfig } from 'cypress';

export default defineConfig({
  e2e: {
    baseUrl: 'http://localhost:4200',
    specPattern: 'cypress/e2e/**/*.cy.ts',
    supportFile: 'cypress/support/e2e.ts',
    defaultCommandTimeout: 8000,
    viewportWidth: 1280,
    viewportHeight: 720,
    // URL da API usada por cy.login e pelas chamadas diretas dos specs; sobrescreva com --env apiUrl=<url>.
    env: { apiUrl: 'http://localhost:7219' },
  }
});
