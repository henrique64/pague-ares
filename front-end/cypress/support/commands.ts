declare namespace Cypress {
  interface Chainable {
    login(username: string, password: string): Chainable<void>;
  }
}

Cypress.Commands.add('login', (username: string, password: string) => {
  // URL da API dos testes: padrão em cypress.config.ts (env.apiUrl); sobrescreva com --env apiUrl=<url>.
  const apiUrl = Cypress.env('apiUrl');
  cy.request('POST', `${apiUrl}/api/auth`, { username, password }).then((response) => {
    if (response.body.success && response.body.data?.token) {
      window.localStorage.setItem('Token', JSON.stringify(response.body.data));
    }
  });
});
