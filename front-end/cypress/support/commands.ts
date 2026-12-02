declare namespace Cypress {
  interface Chainable {
    login(username: string, password: string): Chainable<void>;
  }
}

Cypress.Commands.add('login', (username: string, password: string) => {
  // URL da API dos testes: padrão local (7219); sobrescreva com --env apiUrl=<url> para testar um ambiente implantado.
  const apiUrl = Cypress.env('apiUrl') ?? 'http://localhost:7219';
  cy.request('POST', `${apiUrl}/api/auth`, { username, password }).then((response) => {
    if (response.body.success && response.body.data?.token) {
      window.localStorage.setItem('Token', JSON.stringify(response.body.data));
    }
  });
});
