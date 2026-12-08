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

        public const string TituloRddv = "RDDV - Relatório de Despesas de Viagem";

        /// <summary>Categorias de despesa do resumo do RDDV (códigos 1 a 12 de <see cref="RotulosExportacao.TipoDespesa"/>).</summary>
        private const int QuantidadeCategoriasDespesa = 12;

        /// <summary>Notas fixas do rodapé do relatório do RDDV (<c>rddv-report.component.html</c>, linhas 196-214), uma por parágrafo.</summary>
        private static readonly string[] NotasRddv =
        [
            "Atenção, é obrigatório apresentar todos os comprovantes das despesas relacionadas neste formulário.",
            "Não serão aceitos comprovantes de pagamento em cartões (crédito/débito) para comprovação de despesas.",
            "Passagens e táxi, é obrigatório o preenchimento do trajeto no verso do recibo.",
            "Para o campo \"Uso do veículo próprio\", é obrigatório preenchimento do trajeto no campo de Observações.",
            "Para reembolso das despesas de alimentação deverá ser preenchido no verso do comprovante o nome de todas pessoas que fizeram a refeição.",
            "Todas as despesas relacionadas no campo \"Outros\" deverão ser detalhadas no campo Observações."
        ];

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
        /// como na tela. A autorização anexada (tipo 9) tem tabela própria só com <c>TipoAutorizacao = 1</c>; nos demais
        /// casos, fica com os outros arquivos anexados.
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
        /// <item>A tabela "Autorização anexada" só existe com <c>TipoAutorizacao = 1</c>. Com outro <c>TipoAutorizacao</c>, os
        /// anexos do tipo 9 (Autorização) entram em "Arquivos anexados", numerados como os demais (<c>DOC n</c>), para não
        /// sumirem da capa; a tela esconde só o título da tabela de autorização e continua listando esses anexos nela, sem
        /// título, como <c>AUT n</c>.</item>
        /// <item>Texto em alfabeto que a Roboto não cobre (chinês, japonês, coreano e outros fora dos alfabetos latino,
        /// grego e cirílico) e emoji saem como quadrados: a fonte embutida é a Roboto completa, sem fonte de reserva.</item>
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

            // A autorização (tipo 9) só sai à parte quando há a tabela "Autorização anexada"; sem ela, entra na lista dos
            // arquivos anexados, para que nenhum anexo do título suma da capa.
            var autorizacaoAParte = s.TipoAutorizacao == TipoAutorizacaoPorAnexo;
            blocos.Add(TabelaAnexos("Arquivos anexados", "DOC",
                doTitulo.Where(a => !autorizacaoAParte || a.IdTipoDocumento != IdTipoDocumentoAutorizacao), "Nenhum arquivo anexado."));

            if (autorizacaoAParte)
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

        /// <summary>
        /// Monta a capa do RDDV, espelhando o relatório imprimível da tela
        /// (<c>rddv-report.component.html</c> e <c>.ts</c>). <paramref name="despesas"/> são as despesas do título (as de
        /// outro RDDV são ignoradas) e saem na ordem recebida, como a tela. Os totais são só exibição: calculados na hora a
        /// partir dos registros, sem gravar nada.
        /// </summary>
        /// <remarks>
        /// Aritmética do resumo, igual à do <c>.ts</c> da tela: <c>Diária</c> = <c>ValorDiaria × Diarias</c> só com
        /// <c>DiariaViagem</c> marcado, e 0 quando o produto é negativo ou a quantidade está vazia; categorias = soma das
        /// despesas do mesmo <c>CodigoTipoDespesa</c> (as doze, inclusive as zeradas); <c>Subtotal</c> = soma de
        /// <b>todas</b> as despesas + diária (inclusive despesa com código fora de 1 a 12, que não aparece em nenhuma
        /// categoria); <c>Adiantamento Recebido</c> = <c>ValorAdiantamento</c> só com <c>Adiantamento</c> marcado, senão 0;
        /// <c>Saldo Cartão VTM</c> = <c>SaldoCartaoVtm</c> só com <c>Adiantamento</c> marcado e tipo de viagem maior que 1,
        /// senão 0; <c>Total</c> = (Subtotal − Adiantamento) + Saldo VTM. Sinais e valores negativos são mantidos como
        /// estão.
        /// <para>Divergências em relação ao relatório da tela:</para>
        /// <list type="bullet">
        /// <item>Código: <c>RDDV-000045</c> (o código do pacote, o mesmo da pasta e da planilha); a tela não mostra código.</item>
        /// <item>Departamento: nome vindo da tabela <c>Departamento</c> (o mesmo da planilha), e não a sigla da tabela fixa
        /// <c>departmentList</c> da tela.</item>
        /// <item>Tipo de relatório e tipo da despesa: rótulos de <see cref="RotulosExportacao"/>; a tela deixa em branco o
        /// tipo de despesa fora da lista, e a capa mostra <c>Código n</c>. No resumo, a categoria 9 sai como "Aluguel de
        /// Automóveis" (o texto do back-end, da planilha e da tela de cadastro), onde o resumo da tela diz "Aluguel de
        /// Automóvel".</item>
        /// <item>Valores com o símbolo da moeda do RDDV (<c>R$</c> para Real, <c>US$</c> para Dólar, <c>€</c> para Euro);
        /// moeda fora dessa lista sai só com o número. A tela mostra só o número, com a moeda no campo "Moeda". Todos os
        /// valores usam a moeda do RDDV, como a tela (a moeda de cada despesa não é usada).</item>
        /// <item>Saldo Cartão VTM: a linha só existe com tipo de viagem maior que 1 (internacional); a tela mostra a linha
        /// sempre, com 0,00 nos demais casos. O valor segue a regra do <c>.ts</c>.</item>
        /// <item>Disposição: a tela põe as despesas e o resumo lado a lado; a capa os põe um abaixo do outro, e o resumo
        /// se chama "Resumo" e não "RESUMO". Centro de custo, projeto e PCA ficam numa seção própria, com esse título,
        /// em vez de dividir a linha com outros campos; a finalidade ocupa a largura inteira.</item>
        /// <item>Quebra de página: o resumo nunca é dividido entre páginas (<see cref="TabelaCapa.ManterJunta"/>); se não
        /// cabe no que sobrou da página, passa inteiro para a seguinte, para o Total não ficar sozinho no topo dela. A tela,
        /// sem página, não tem esse caso.</item>
        /// <item>Data de emissão, vencimento e período saem como estão gravados, sem conversão de fuso, o mesmo
        /// tratamento da planilha. O "//" solto da linha do período, na tela, não é reproduzido.</item>
        /// <item>"Data do Relatório" (hora em que a tela foi aberta) não existe: o rodapé de cada página traz o número da
        /// exportação e a data e a hora em que o pacote foi gerado.</item>
        /// <item>Notas do rodapé: as seis notas fixas da tela, uma por parágrafo, sob o título "Notas:".</item>
        /// <item>Texto em alfabeto que a Roboto não cobre (chinês, japonês, coreano e outros fora dos alfabetos latino,
        /// grego e cirílico) e emoji saem como quadrados: a fonte embutida é a Roboto completa, sem fonte de reserva.</item>
        /// </list>
        /// </remarks>
        public static ModeloCapa MontarRddv(RddvExportacao rddv, IReadOnlyList<DespesaRddvExportacao> despesas)
        {
            ArgumentNullException.ThrowIfNull(rddv);
            ArgumentNullException.ThrowIfNull(despesas);

            var r = rddv;
            var simbolo = SimboloMoeda(r.Moeda);
            string Valor(decimal valor) => Moeda(valor, simbolo);

            var doTitulo = despesas.Where(d => d.IdRddv == r.Id).ToList();

            var totalDiaria = TotalDiaria(r);
            var subtotal = doTitulo.Sum(d => d.Valor) + totalDiaria;
            var adiantamento = r.Adiantamento == true ? r.ValorAdiantamento : 0m;
            var mostraVtm = r.IdTipoViagem > 1;
            var saldoVtm = r.Adiantamento == true && mostraVtm ? r.SaldoCartaoVtm : 0m;
            var total = subtotal - adiantamento + saldoVtm;

            var resumo = new List<IReadOnlyList<string>> { new[] { "Diária", Valor(totalDiaria) } };
            for (var codigo = 1; codigo <= QuantidadeCategoriasDespesa; codigo++)
            {
                resumo.Add([RotulosExportacao.TipoDespesa(codigo), Valor(doTitulo.Where(d => d.CodigoTipoDespesa == codigo).Sum(d => d.Valor))]);
            }

            var posicaoSubtotal = resumo.Count;
            resumo.Add(["Subtotal", Valor(subtotal)]);
            resumo.Add(["Adiantamento Recebido", Valor(adiantamento)]);
            if (mostraVtm) resumo.Add(["Saldo Cartão VTM", Valor(saldoVtm)]);
            var posicaoTotal = resumo.Count;
            resumo.Add(["Total", Valor(total)]);

            var aprovador = r.TipoAutorizacao == TipoAutorizacaoPorAnexo
                ? RotulosExportacao.TipoAutorizacao(TipoAutorizacaoPorAnexo)
                : Texto(r.Gestor);

            var blocos = new List<BlocoCapa>
            {
                new SecaoCapa("Relatório",
                [
                    new("Código", Texto(r.Codigo)),
                    new("Funcionário", Texto(r.NomeFuncionario)),
                    new("CPF", Texto(r.Cpf)),
                    new("Local", Texto(r.LocalViagem)),
                    new("Departamento", Texto(r.Departamento)),
                    new("Tipo de relatório", Texto(r.TipoRelatorio)),
                    new("Moeda", Texto(r.Moeda)),
                    new("Data de emissão", Data(r.DataCadastro)),
                    new("Vencimento", Data(r.DataVencimento)),
                    new("Período de viagem", Periodo(r.DataInicio, r.DataFim)),
                    new("Aprovador", aprovador),
                    new("Finalidade", Texto(r.Finalidade)) { LinhaInteira = true }
                ]) { Colunas = 3 },
                new SecaoCapa("Centro de custo, projeto e PCA",
                [
                    new("Centro de custo", Texto(r.CentroCusto)),
                    new("Projeto", Texto(r.Projeto)),
                    new("PCA", Texto(r.Pca))
                ]) { Colunas = 3 },
                new TabelaCapa("Despesas", ["Data", "Tipo", "Valor"],
                    doTitulo.Select(d => (IReadOnlyList<string>)[Data(d.DataDespesa), Texto(d.TipoDespesa), Valor(d.Valor)]).ToList(),
                    "Nenhuma despesa lançada.") { Larguras = [1.2, 3, 1.6], ColunasADireita = [2] },
                new TabelaCapa("Resumo", ["Item", "Valor"], resumo, null)
                {
                    Larguras = [3, 1.6],
                    ColunasADireita = [1],
                    LinhasEmNegrito = [posicaoSubtotal, posicaoTotal],
                    // Cabe numa página (até 17 linhas) e é lido de uma vez: dividida, deixava o Total sozinho no topo da página seguinte.
                    ManterJunta = true
                },
                new SecaoCapa("Observações do relatório",
                [
                    new("Observações", Texto(r.Observacao)) { LinhaInteira = true }
                ]),
                new SecaoCapa("Dados bancários para pagamento do reembolso",
                [
                    new("Banco", Texto(r.Banco)),
                    new("Agência", Texto(r.Agencia)),
                    new("Conta", Texto(r.Conta))
                ]) { Colunas = 3 },
                new ParagrafoCapa("Notas:")
            };

            blocos.AddRange(NotasRddv.Select(nota => new ParagrafoCapa(nota)));

            return new ModeloCapa(TituloRddv, r.Codigo, blocos);
        }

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

        /// <summary>
        /// <c>totalDiaria</c> do <c>.ts</c>: <c>ValorDiaria × Diarias</c> só com a diária de viagem marcada; quantidade vazia
        /// (que no JavaScript dá <c>NaN</c> ou 0) e produto negativo valem 0.
        /// </summary>
        private static decimal TotalDiaria(RddvExportacao r)
        {
            if (r.DiariaViagem != true) return 0m;

            var total = r.ValorDiaria * (r.Diarias ?? 0m);
            return total < 0m ? 0m : total;
        }

        /// <summary>Símbolo da moeda do RDDV (o texto gravado é o nome da moeda do cadastro); vazio quando não é conhecida.</summary>
        internal static string SimboloMoeda(string? moeda) => (moeda ?? "").Trim().ToUpperInvariant() switch
        {
            "REAL" or "BRL" or "R$" => "R$",
            "DÓLAR" or "DOLAR" or "USD" or "US$" => "US$",
            "EURO" or "EUR" or "€" => "€",
            _ => ""
        };

        /// <summary>Valor com o símbolo da moeda; sem símbolo (moeda desconhecida), só o número.</summary>
        internal static string Moeda(decimal valor, string simbolo) =>
            simbolo.Length == 0 ? valor.ToString("#,##0.00", FormatoNumeroBrasil) : Dinheiro(valor, simbolo);

        /// <summary>Período de viagem como na tela, <c>início a fim</c>; vazio quando as duas datas faltam.</summary>
        private static string Periodo(DateTime? inicio, DateTime? fim) =>
            inicio is null && fim is null ? "" : $"{Data(inicio)} a {Data(fim)}";

        private static TabelaCapa TabelaAnexos(string titulo, string prefixo, IEnumerable<AnexoExportacao> anexos, string textoSemLinhas) =>
            new(titulo, ["ID", "Documento", "Nome do arquivo"],
                anexos.Select(a => (IReadOnlyList<string>)[$"{prefixo} {a.Indice}", Texto(a.TipoDocumento), Texto(a.NomeOriginal)]).ToList(),
                textoSemLinhas) { Larguras = [1, 2.2, 6] };
    }
}
