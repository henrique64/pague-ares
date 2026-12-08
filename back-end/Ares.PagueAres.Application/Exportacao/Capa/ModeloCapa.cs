namespace Ares.PagueAres.Application.Exportacao.Capa
{
    /// <summary>
    /// Dados do rodapé de todas as páginas da capa: número da exportação, quando o pacote foi gerado e o rótulo do fuso
    /// (o mesmo texto do LEIA-ME, por exemplo <c>horário de Brasília, UTC-03:00</c>).
    /// </summary>
    public sealed record RodapeCapa(int IdExportacao, DateTimeOffset GeradoEm, string RotuloFuso);

    /// <summary>Um bloco do corpo da capa. O renderizador desenha os blocos na ordem do modelo.</summary>
    public abstract record BlocoCapa;

    /// <summary>
    /// Um par rótulo/valor de uma <see cref="SecaoCapa"/>. O valor já vem formatado (data, dinheiro, sim/não).
    /// </summary>
    public sealed record CampoCapa(string Rotulo, string Valor)
    {
        /// <summary>
        /// Ocupa a largura inteira da seção, como os campos de texto livre da tela (descrição, parceiro, observações).
        /// Esses campos são desenhados como parágrafo, e não como célula de tabela, para que um texto longo possa
        /// continuar na página seguinte.
        /// </summary>
        public bool LinhaInteira { get; init; }
    }

    /// <summary>Seção de campos em grade, com <see cref="Colunas"/> colunas de mesma largura.</summary>
    public sealed record SecaoCapa(string Titulo, IReadOnlyList<CampoCapa> Campos) : BlocoCapa
    {
        /// <summary>Quantidade de colunas da grade; os campos preenchem as linhas da esquerda para a direita.</summary>
        public int Colunas { get; init; } = 4;
    }

    /// <summary>
    /// Tabela com cabeçalho (repetido em cada página quando a tabela quebra). Sem linhas, mostra
    /// <see cref="TextoSemLinhas"/> abaixo do cabeçalho, quando informado.
    /// </summary>
    public sealed record TabelaCapa(string Titulo, IReadOnlyList<string> Cabecalhos,
        IReadOnlyList<IReadOnlyList<string>> Linhas, string? TextoSemLinhas) : BlocoCapa
    {
        /// <summary>
        /// Pesos relativos da largura de cada coluna, na ordem de <see cref="Cabecalhos"/>. Nulo: colunas de mesma largura.
        /// </summary>
        public IReadOnlyList<double>? Larguras { get; init; }

        /// <summary>
        /// Posições (a partir de 0) das colunas alinhadas à direita, cabeçalho incluído; usado nas colunas de valores
        /// monetários. Nulo: todas à esquerda.
        /// </summary>
        public IReadOnlyList<int>? ColunasADireita { get; init; }

        /// <summary>
        /// Posições (a partir de 0, sem contar o cabeçalho) das linhas de dados em negrito, como o Subtotal e o Total do
        /// resumo do RDDV. Nulo: nenhuma.
        /// </summary>
        public IReadOnlyList<int>? LinhasEmNegrito { get; init; }

        /// <summary>
        /// Tabela curta que não pode ser dividida entre páginas (o resumo do RDDV): o cabeçalho e todas as linhas ficam
        /// na mesma página, e a tabela inteira passa para a página seguinte quando não cabe no que sobrou da atual. Sem
        /// isso, o MigraDoc pode deixar só a última linha (o total) sozinha no topo da página seguinte, com o cabeçalho
        /// repetido. Só vale para tabela que cabe numa página; as tabelas longas (os anexos da solicitação, as despesas)
        /// continuam quebrando onde a página acaba.
        /// </summary>
        public bool ManterJunta { get; init; }
    }

    /// <summary>Parágrafo de texto corrido (por exemplo, as notas fixas do rodapé do relatório do RDDV).</summary>
    public sealed record ParagrafoCapa(string Texto) : BlocoCapa;

    /// <summary>
    /// Conteúdo de uma capa, sem nada de PDF: <see cref="Titulo"/> é o título do relatório da tela (também o título
    /// dos metadados do PDF) e <see cref="Codigo"/> é o código do título (<c>SOL-000123</c>, <c>RDDV-000045</c>).
    /// </summary>
    public sealed record ModeloCapa(string Titulo, string Codigo, IReadOnlyList<BlocoCapa> Blocos);
}
