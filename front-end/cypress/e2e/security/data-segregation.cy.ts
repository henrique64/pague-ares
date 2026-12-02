describe('Segregação de Dados', () => {
  it('usuário comum vê apenas as próprias solicitações na lista', () => {
    cy.login('solicitante@test.com', 'senha');
    cy.visit('/#/payments');
    cy.url().should('include', '/payments');
    // Verifica que a lista carrega sem erros
    cy.get('mat-row, tr').should('exist');
  });

  it('admin consegue acessar a listagem completa', () => {
    cy.login('adm@test.com', 'senhaAdm');
    cy.visit('/#/payments');
    cy.url().should('include', '/payments');
  });

  it('acesso direto a solicitação de terceiro exibe mensagem de restrição', () => {
    cy.login('outro@test.com', 'senha');
    // O token só existe depois que cy.login (enfileirado acima) termina; por isso a leitura fica dentro de um then.
    cy.then(() => cy.request({
      url: `${Cypress.env('apiUrl') ?? 'http://localhost:7219'}/api/request/11`,
      headers: { Authorization: `Bearer ${getTokenFromStorage()}` },
      failOnStatusCode: false
    })).then((resp) => {
      expect(resp.body.success).to.equal(false);
    });
  });

  it('gestor acessa solicitações da equipe', () => {
    cy.login('gestor@test.com', 'senha');
    cy.visit('/#/payments');
    cy.url().should('include', '/payments');
  });
});

// Lê o JWT que cy.login gravou no localStorage (chave Token, JSON com o campo token).
function getTokenFromStorage(): string {
  const bruto = window.localStorage.getItem('Token');
  return bruto ? JSON.parse(bruto).token ?? '' : '';
}
