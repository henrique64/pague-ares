using System.Globalization;
using Ares.PagueAres.Domain.Enums;

namespace Ares.PagueAres.Application.Exportacao.Capa
{
    /// <summary>
    /// Capa em PDF de cada título do pacote de exportação (<c>00-CAPA-&lt;código&gt;.pdf</c>, na pasta do título): a tela
    /// imprimível da Solicitação (<c>front-end/src/app/payment-report</c>) ou do RDDV (<c>front-end/src/app/rddv-report</c>),
    /// com centro de custo, projeto e PCA.
    /// <para>
    /// <c>Montar*</c> são funções puras que só formatam os registros da exportação num <see cref="ModeloCapa"/> (testáveis sem
    /// PDF); <see cref="Renderizar"/> é a única parte que conhece MigraDoc. A capa só usa metadados: nunca lê o conteúdo de
    /// um anexo.
    /// </para>
    /// <para>
    /// Formatação: datas <c>dd/MM/yyyy</c> (e <c>dd/MM/yyyy HH:mm</c> para aprovações), dinheiro no padrão brasileiro com o
    /// símbolo da moeda (<c>R$ 1.234,56</c>), booleanos como Sim/Não. As datas saem como estão gravadas no banco, sem
    /// conversão de fuso, o mesmo tratamento que <see cref="PlanilhaExportacao"/> dá aos mesmos campos. A formatação não
    /// depende da cultura do servidor (nem do ICU do contêiner).
    /// </para>
    /// </summary>
    public static class CapaExportacao
    {
        public const string PrefixoArquivo = "00-CAPA-";
        public const string TituloSolicitacao = "Solicitação de Pagamento";

        /// <summary><c>IdTipoDocumento</c> da autorização anexada (filtro <c>idTipoDocumento === 9</c> do relatório da tela).</summary>
        public const int IdTipoDocumentoAutorizacao = 9;

        /// <summary><c>TipoAutorizacao</c> "Por Anexo": só com ele o relatório mostra a tabela "Autorização anexada".</summary>
        public const int TipoAutorizacaoPorAnexo = 1;

        private static readonly NumberFormatInfo FormatoNumeroBrasil = new()
        {
            NumberDecimalSeparator = ",",
            NumberGroupSeparator = ".",
            NegativeSign = "-"
        };

        /// <summary>Nome da capa dentro da pasta do título: <c>00-CAPA-SOL-000123.pdf</c>.</summary>
        public static string NomeArquivo(string codigoTitulo)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(codigoTitulo);
            return PrefixoArquivo + codigoTitulo + ".pdf";
        }

        /// <summary>
        /// Monta a capa da Solicitação, espelhando o relatório imprimível da tela
        /// (<c>payment-report.component.html</c>). <paramref name="anexos"/> são os metadados dos anexos do título; anexos de
        /// outro título são ignorados. Os anexos saem na ordem de <c>Indice</c> (depois do id), numerados pelo <c>Indice</c>,
        /// como na tela.
        /// </summary>
        /// <remarks>
        /// Divergências em relação ao relatório da tela:
        /// <list type="bullet">
        /// <item>Código: <c>SOL-000123</c> (o código do pacote, o mesmo da pasta e da planilha), e não o <c>SO-123</c> da tela.</item>
        /// <item>Valor: com o símbolo <c>R$</c>; a tela mostra só o número.</item>
        /// <item>"Data do Relatório" (hora em que a tela foi aberta) não existe: o rodapé de cada página traz o número da
        /// exportação e a data e a hora em que o pacote foi gerado.</item>
        /// <item>Área: nome do departamento vindo da tabela <c>Departamento</c> (o mesmo da planilha), e não a sigla da tabela
        /// fixa <c>departmentList</c> da tela.</item>
        /// <item>Tipo de documento dos anexos: nome vindo da tabela <c>TipoDocumento</c> (o mesmo da planilha), e não a tabela
        /// fixa <c>attachmentTypes</c> da tela.</item>
        /// <item>Status do gestor, do financeiro e da contabilidade: rótulos de <see cref="RotulosExportacao"/>, que tratam
        /// nulo e 0 como "Aguardando ..."; a tela deixa esses valores em branco. Os três status saem numa única tabela
        /// "Situação da aprovação" (etapa, status e observação), e não em três tabelas separadas.</item>
        /// <item>Observação do financeiro: a tela rotula a coluna como "Observacao do Gestor da Área" (cópia da tabela do
        /// gestor); a capa usa "Observação do financeiro".</item>
        /// <item>Tipo de autorização: <see cref="RotulosExportacao.TipoAutorizacao"/>; um código fora de 1 e 2 (inclusive 0)
        /// sai como <c>Código n</c>, onde a tela deixa em branco.</item>
        /// <item>Data de aprovação: a data e a hora da aprovação do gestor (<c>DataAprovacaoGestor</c>), vazia enquanto o
        /// gestor não aprova. A tela mostra a data da solicitação (<c>dataSolicitacao</c>) quando o gestor aprovou ou quando
        /// a autorização é por anexo.</item>
        /// <item>Centro de custo, projeto e PCA ficam numa seção própria, com esse título, em vez de dividir a linha com tipo
        /// de solicitação, parcelamento e forma de pagamento.</item>
        /// <item>Rótulos por extenso: "Código", "Quantidade de parcelas", "Código do parceiro", "CNPJ/CPF" e "Conta", onde a
        /// tela usa "Cod Sistema", "QT Parc.", "Cod Parceiro", "CNPJ" e "Conta Corrente".</item>
        /// <item>A tabela "Autorização anexada" só existe com <c>TipoAutorizacao = 1</c>; a tela esconde só o título dela e
        /// deixa o cabeçalho da tabela vazio nos demais casos.</item>
        /// </list>
        /// </remarks>
        public static ModeloCapa MontarSolicitacao(SolicitacaoExportacao solicitacao, IReadOnlyList<AnexoExportacao> anexos)
        {
            ArgumentNullException.ThrowIfNull(solicitacao);
            ArgumentNullException.ThrowIfNull(anexos);

            var s = solicitacao;
            var blocos = new List<BlocoCapa>
            {
                new SecaoCapa("Solicitação",
                [
                    new("Código", Texto(s.Codigo)),
                    new("Valor", Dinheiro(s.Valor)),
                    new("Vencimento", Data(s.DataVencimento)),
                    new("Data de emissão", Data(s.DataSolicitacao)),
                    new("Solicitante", Texto(s.Solicitante)),
                    new("Área", Texto(s.Departamento)),
                    new("Tipo de solicitação", Texto(s.TipoSolicitacao)),
                    new("Forma de pagamento", Texto(s.FormaPagamento)),
                    new("Parcelado", SimNao(s.Parcelado)),
                    new("Quantidade de parcelas", Inteiro(s.Parcelas)),
                    new("Descrição do pagamento", Texto(s.Descricao)) { LinhaInteira = true }
                ]),
                new SecaoCapa("Centro de custo, projeto e PCA",
                [
                    new("Centro de custo", Texto(s.CentroCusto)),
                    new("Projeto", Texto(s.Projeto)),
                    new("PCA", Texto(s.Pca))
                ]) { Colunas = 3 },
                new SecaoCapa("Parceiro",
                [
                    new("Parceiro", Texto(s.NomeParceiro)) { LinhaInteira = true },
                    new("Código do parceiro", Texto(s.CodigoParceiro)),
                    new("CNPJ/CPF", Texto(s.DocumentoParceiro)),
                    new("Banco", Texto(s.Banco)),
                    new("Agência", Texto(s.Agencia)),
                    new("Conta", Texto(s.Conta))
                ]) { Colunas = 5 },
                new SecaoCapa("Observações do solicitante",
                [
                    new("Observações", Texto(s.Observacao)) { LinhaInteira = true }
                ])
            };

            var doTitulo = anexos
                .Where(a => a.TipoTitulo == TipoTituloExportacao.Solicitacao && a.IdTitulo == s.Id)
                .OrderBy(a => a.Indice)
                .ThenBy(a => a.IdAnexo)
                .ToList();

            blocos.Add(TabelaAnexos("Arquivos anexados", "DOC",
                doTitulo.Where(a => a.IdTipoDocumento != IdTipoDocumentoAutorizacao), "Nenhum arquivo anexado."));

            if (s.TipoAutorizacao == TipoAutorizacaoPorAnexo)
            {
                blocos.Add(TabelaAnexos("Autorização anexada", "AUT",
                    doTitulo.Where(a => a.IdTipoDocumento == IdTipoDocumentoAutorizacao), "Nenhuma autorização anexada."));
            }

            blocos.Add(new SecaoCapa("Autorização",
            [
                new("Tipo de autorização", RotulosExportacao.TipoAutorizacao(s.TipoAutorizacao)),
                new("Gestor autorizador", Texto(s.Gestor)),
                new("Data de aprovação", DataHora(s.DataAprovacaoGestor))
            ]) { Colunas = 3 });

            blocos.Add(new TabelaCapa("Situação da aprovação", ["Etapa", "Status", "Observação"],
            [
                ["Gestor", Texto(s.StatusGestor), Texto(s.ObservacaoGestor)],
                ["Financeiro", Texto(s.StatusFinanceiro), Texto(s.ObservacaoSetor)],
                ["Contabilidade", Texto(s.StatusContabil), ""]
            ], null) { Larguras = [1.2, 2, 5] });

            return new ModeloCapa(TituloSolicitacao, s.Codigo, blocos);
        }

        /// <summary>Monta a capa do RDDV, espelhando o relatório imprimível da tela (<c>rddv-report</c>).</summary>
        public static ModeloCapa MontarRddv(RddvExportacao rddv, IReadOnlyList<DespesaRddvExportacao> despesas) =>
            throw new NotImplementedException("A capa do RDDV ainda não foi implementada.");

        /// <summary>Desenha o modelo em PDF (A4 retrato, fonte Roboto embutida) e devolve os bytes do arquivo.</summary>
        public static byte[] Renderizar(ModeloCapa modelo, RodapeCapa rodape) => RenderizadorCapa.Renderizar(modelo, rodape);

        public static byte[] GerarSolicitacao(SolicitacaoExportacao s, IReadOnlyList<AnexoExportacao> anexos, RodapeCapa rodape) =>
            Renderizar(MontarSolicitacao(s, anexos), rodape);

        public static byte[] GerarRddv(RddvExportacao r, IReadOnlyList<DespesaRddvExportacao> despesas, RodapeCapa rodape) =>
            Renderizar(MontarRddv(r, despesas), rodape);

        /// <summary>Valor monetário no padrão brasileiro com o símbolo da moeda: <c>R$ 1.234,56</c>.</summary>
        internal static string Dinheiro(decimal valor, string simbolo = "R$") =>
            $"{simbolo} {valor.ToString("#,##0.00", FormatoNumeroBrasil)}";

        internal static string Data(DateTime? data) =>
            data?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

        internal static string DataHora(DateTime? data) =>
            data?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) ?? "";

        /// <summary>Sim, Não, ou vazio para nulo (a tela mostra um espaço em branco).</summary>
        internal static string SimNao(bool? valor) => valor is null ? "" : valor.Value ? "Sim" : "Não";

        internal static string Inteiro(int? valor) => valor?.ToString(CultureInfo.InvariantCulture) ?? "";

        /// <summary>Texto como está, sem espaços nas pontas; nulo vira vazio (a tela mostra o campo em branco).</summary>
        internal static string Texto(string? valor) => valor?.Trim() ?? "";

        private static TabelaCapa TabelaAnexos(string titulo, string prefixo, IEnumerable<AnexoExportacao> anexos, string textoSemLinhas) =>
            new(titulo, ["ID", "Documento", "Nome do arquivo"],
                anexos.Select(a => (IReadOnlyList<string>)[$"{prefixo} {a.Indice}", Texto(a.TipoDocumento), Texto(a.NomeOriginal)]).ToList(),
                textoSemLinhas) { Larguras = [1, 2.2, 6] };
    }
}
