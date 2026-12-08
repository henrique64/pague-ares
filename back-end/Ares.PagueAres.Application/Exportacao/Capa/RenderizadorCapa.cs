using System.Globalization;
using System.Text;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;

namespace Ares.PagueAres.Application.Exportacao.Capa
{
    /// <summary>
    /// Desenha um <see cref="ModeloCapa"/> em PDF com MigraDoc: A4 retrato, logo e título no topo, blocos na ordem do
    /// modelo e rodapé em todas as páginas. É a única parte da capa que conhece MigraDoc; o conteúdo vem pronto do modelo.
    /// </summary>
    internal static class RenderizadorCapa
    {
        private const string RecursoLogo = "Ares.PagueAres.Capa.Logo.png";
        private const string Autor = "PagueAres";

        private const string EstiloRotulo = "RotuloCapa";
        private const string EstiloTituloBloco = "TituloBlocoCapa";
        private const string EstiloRodape = "RodapeCapa";

        private const double MargemMm = 15;
        private const double LarguraUtilMm = 210 - 2 * MargemMm;

        private static readonly Color CorBorda = new(0xFF, 0xBF, 0xBF, 0xBF);
        private static readonly Color CorCabecalho = new(0xFF, 0xE8, 0xE8, 0xE8);
        private static readonly Color CorRotulo = new(0xFF, 0x60, 0x60, 0x60);

        // O MigraDoc lê a imagem de uma string "base64:..."; a conversão é feita uma vez por processo.
        private static readonly Lazy<string> Logo =
            new(() => "base64:" + Convert.ToBase64String(RecursosCapa.Ler(RecursoLogo)));

        public static byte[] Renderizar(ModeloCapa modelo, RodapeCapa rodape)
        {
            var documento = MontarDocumento(modelo, rodape);

            var renderizador = new PdfDocumentRenderer { Document = documento };
            renderizador.RenderDocument();
            // O PDFsharp grava a data com o deslocamento do fuso do servidor; a hora local do servidor mantém o instante certo.
            renderizador.PdfDocument.Info.CreationDate = rodape.GeradoEm.LocalDateTime;

            using var saida = new MemoryStream();
            renderizador.PdfDocument.Save(saida, false);
            return saida.ToArray();
        }

        /// <summary>
        /// Monta o documento do MigraDoc (estilos, cabeçalho, rodapé e blocos) sem desenhá-lo. Separado de
        /// <see cref="Renderizar"/> para que os testes possam pedir ao MigraDoc em que página cada tabela caiu, sem depender
        /// de ler texto de dentro do PDF.
        /// </summary>
        internal static Document MontarDocumento(ModeloCapa modelo, RodapeCapa rodape)
        {
            ArgumentNullException.ThrowIfNull(modelo);
            ArgumentNullException.ThrowIfNull(rodape);

            ResolvedorFontesCapa.GarantirRegistro();

            var documento = new Document();
            documento.Info.Title = Limpar(modelo.Titulo);
            documento.Info.Subject = Limpar(modelo.Codigo);
            documento.Info.Author = Autor;
            DefinirEstilos(documento);

            var secao = documento.AddSection();
            var pagina = secao.PageSetup;
            pagina.PageFormat = PageFormat.A4;
            pagina.Orientation = Orientation.Portrait;
            pagina.PageWidth = Unit.FromMillimeter(210);
            pagina.PageHeight = Unit.FromMillimeter(297);
            pagina.TopMargin = Unit.FromMillimeter(MargemMm);
            pagina.LeftMargin = Unit.FromMillimeter(MargemMm);
            pagina.RightMargin = Unit.FromMillimeter(MargemMm);
            pagina.BottomMargin = Unit.FromMillimeter(MargemMm + 5);
            pagina.FooterDistance = Unit.FromMillimeter(8);

            Cabecalho(secao, modelo);
            Rodape(secao, rodape);

            foreach (var bloco in modelo.Blocos)
            {
                switch (bloco)
                {
                    case SecaoCapa s:
                        Secao(secao, s);
                        break;
                    case TabelaCapa t:
                        Tabela(secao, t);
                        break;
                    case ParagrafoCapa p:
                        var paragrafo = secao.AddParagraph();
                        paragrafo.Format.SpaceBefore = Unit.FromPoint(4);
                        paragrafo.Format.Font.Size = 8;
                        AdicionarTexto(paragrafo, p.Texto);
                        break;
                    default:
                        throw new NotSupportedException($"Bloco de capa não suportado: {bloco?.GetType().Name ?? "nulo"}.");
                }
            }

            return documento;
        }

        private static void DefinirEstilos(Document documento)
        {
            var normal = documento.Styles[StyleNames.Normal]!;
            normal.Font.Name = ResolvedorFontesCapa.Familia;
            normal.Font.Size = 9;

            var rodape = documento.Styles[StyleNames.Footer]!;
            rodape.Font.Name = ResolvedorFontesCapa.Familia;

            var rotulo = documento.Styles.AddStyle(EstiloRotulo, StyleNames.Normal);
            rotulo.Font.Size = 7;
            rotulo.Font.Color = CorRotulo;

            var tituloBloco = documento.Styles.AddStyle(EstiloTituloBloco, StyleNames.Normal);
            tituloBloco.Font.Size = 9.5;
            tituloBloco.Font.Bold = true;
            tituloBloco.ParagraphFormat.SpaceBefore = Unit.FromPoint(10);
            tituloBloco.ParagraphFormat.SpaceAfter = Unit.FromPoint(3);
            tituloBloco.ParagraphFormat.KeepWithNext = true;

            var estiloRodape = documento.Styles.AddStyle(EstiloRodape, StyleNames.Footer);
            estiloRodape.Font.Size = 7;
            estiloRodape.Font.Color = CorRotulo;
            estiloRodape.ParagraphFormat.Alignment = ParagraphAlignment.Center;
        }

        private static void Cabecalho(Section secao, ModeloCapa modelo)
        {
            var tabela = secao.AddTable();
            tabela.Borders.Visible = false;
            tabela.AddColumn(Unit.FromMillimeter(LarguraUtilMm / 2));
            tabela.AddColumn(Unit.FromMillimeter(LarguraUtilMm / 2));

            var linha = tabela.AddRow();
            linha.VerticalAlignment = VerticalAlignment.Center;

            var imagem = linha.Cells[0].AddImage(Logo.Value);
            imagem.Width = Unit.FromMillimeter(55);
            imagem.LockAspectRatio = true;

            var titulo = linha.Cells[1].AddParagraph();
            titulo.Format.Alignment = ParagraphAlignment.Right;
            titulo.Format.Font.Size = 13;
            titulo.Format.Font.Bold = true;
            AdicionarTexto(titulo, modelo.Titulo.ToUpper(CultureInfo.InvariantCulture));

            var codigo = linha.Cells[1].AddParagraph();
            codigo.Format.Alignment = ParagraphAlignment.Right;
            codigo.Format.Font.Size = 11;
            codigo.Format.Font.Bold = true;
            AdicionarTexto(codigo, modelo.Codigo);

            secao.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);
        }

        private static void Rodape(Section secao, RodapeCapa rodape)
        {
            var paragrafo = secao.Footers.Primary.AddParagraph();
            paragrafo.Style = EstiloRodape;
            var geradoEm = rodape.GeradoEm.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            AdicionarTexto(paragrafo, $"Exportação nº {rodape.IdExportacao} · gerada em {geradoEm} ({rodape.RotuloFuso}) · página ");
            paragrafo.AddPageField();
            paragrafo.AddText(" de ");
            paragrafo.AddNumPagesField();
        }

        private static void TituloBloco(Section secao, string titulo)
        {
            if (string.IsNullOrWhiteSpace(titulo)) return;

            var paragrafo = secao.AddParagraph();
            paragrafo.Style = EstiloTituloBloco;
            AdicionarTexto(paragrafo, titulo.ToUpper(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Campos comuns em grade de <see cref="SecaoCapa.Colunas"/> colunas; um campo de linha inteira interrompe a grade
        /// e sai como parágrafo com borda, que pode quebrar de página (uma linha de tabela do MigraDoc não quebra).
        /// </summary>
        private static void Secao(Section secao, SecaoCapa modelo)
        {
            TituloBloco(secao, modelo.Titulo);

            var colunas = Math.Max(1, modelo.Colunas);
            Table? grade = null;
            Row? linha = null;
            var coluna = 0;

            foreach (var campo in modelo.Campos)
            {
                if (campo.LinhaInteira)
                {
                    grade = null;
                    linha = null;
                    CampoLinhaInteira(secao, campo);
                    continue;
                }

                if (grade is null)
                {
                    grade = NovaTabela(secao, Enumerable.Repeat(1d, colunas).ToList());
                }

                if (linha is null || coluna == colunas)
                {
                    linha = grade.AddRow();
                    coluna = 0;
                }

                var celula = linha.Cells[coluna++];
                celula.AddParagraph(Limpar(campo.Rotulo)).Style = EstiloRotulo;
                AdicionarTexto(celula.AddParagraph(), campo.Valor);
            }
        }

        private static void CampoLinhaInteira(Section secao, CampoCapa campo)
        {
            var paragrafo = secao.AddParagraph();
            var bordas = paragrafo.Format.Borders;
            bordas.Color = CorBorda;
            bordas.Width = 0.5;
            bordas.Distance = Unit.FromPoint(3);
            paragrafo.Format.LeftIndent = Unit.FromPoint(3);
            paragrafo.Format.RightIndent = Unit.FromPoint(3);
            paragrafo.Format.SpaceBefore = Unit.FromPoint(3);
            paragrafo.Format.SpaceAfter = Unit.FromPoint(3);

            var rotulo = paragrafo.AddFormattedText(Limpar(campo.Rotulo));
            rotulo.Size = 7;
            rotulo.Color = CorRotulo;
            paragrafo.AddLineBreak();
            AdicionarTexto(paragrafo, campo.Valor);
        }

        private static void Tabela(Section secao, TabelaCapa modelo)
        {
            TituloBloco(secao, modelo.Titulo);

            var quantidade = Math.Max(1, modelo.Cabecalhos.Count);
            var pesos = modelo.Larguras is { Count: > 0 } larguras && larguras.Count == quantidade && larguras.All(l => l > 0)
                ? larguras
                : Enumerable.Repeat(1d, quantidade).ToList();

            var tabela = NovaTabela(secao, pesos);

            var cabecalho = tabela.AddRow();
            cabecalho.HeadingFormat = true;
            cabecalho.Shading.Color = CorCabecalho;
            cabecalho.Format.Font.Bold = true;
            for (var i = 0; i < modelo.Cabecalhos.Count; i++)
            {
                var titulo = cabecalho.Cells[i].AddParagraph();
                AlinharSeNecessario(titulo, modelo, i);
                AdicionarTexto(titulo, modelo.Cabecalhos[i]);
            }

            if (modelo.Linhas.Count == 0)
            {
                if (modelo.TextoSemLinhas is not null)
                {
                    var vazia = tabela.AddRow();
                    vazia.Cells[0].MergeRight = quantidade - 1;
                    var paragrafo = vazia.Cells[0].AddParagraph();
                    paragrafo.Format.Font.Italic = true;
                    AdicionarTexto(paragrafo, modelo.TextoSemLinhas);
                }

                return;
            }

            for (var numero = 0; numero < modelo.Linhas.Count; numero++)
            {
                var valores = modelo.Linhas[numero];
                var linha = tabela.AddRow();
                if (modelo.LinhasEmNegrito?.Contains(numero) == true) linha.Format.Font.Bold = true;

                for (var i = 0; i < quantidade && i < valores.Count; i++)
                {
                    var celula = linha.Cells[i].AddParagraph();
                    AlinharSeNecessario(celula, modelo, i);
                    AdicionarTexto(celula, valores[i]);
                }
            }

            // KeepWith = n prende as n linhas seguintes à linha atual na mesma página; na primeira linha (o cabeçalho), prende a
            // tabela inteira. O título do bloco já fica com a tabela pelo KeepWithNext do estilo.
            if (modelo.ManterJunta && tabela.Rows.Count > 1)
            {
                tabela.Rows[0].KeepWith = tabela.Rows.Count - 1;
            }
        }

        private static void AlinharSeNecessario(Paragraph paragrafo, TabelaCapa modelo, int coluna)
        {
            if (modelo.ColunasADireita?.Contains(coluna) == true) paragrafo.Format.Alignment = ParagraphAlignment.Right;
        }

        private static Table NovaTabela(Section secao, IReadOnlyList<double> pesos)
        {
            var tabela = secao.AddTable();
            tabela.Borders.Color = CorBorda;
            tabela.Borders.Width = 0.5;
            tabela.TopPadding = Unit.FromPoint(2);
            tabela.BottomPadding = Unit.FromPoint(2);
            tabela.LeftPadding = Unit.FromPoint(3);
            tabela.RightPadding = Unit.FromPoint(3);

            var total = pesos.Sum();
            foreach (var peso in pesos)
            {
                tabela.AddColumn(Unit.FromMillimeter(LarguraUtilMm * peso / total));
            }

            return tabela;
        }

        /// <summary>Acrescenta o texto ao parágrafo, com as quebras de linha do texto original como quebras de linha do PDF.</summary>
        private static void AdicionarTexto(Paragraph paragrafo, string? texto)
        {
            var linhas = Limpar(texto).Split('\n');
            for (var i = 0; i < linhas.Length; i++)
            {
                if (i > 0) paragrafo.AddLineBreak();
                if (linhas[i].Length > 0) paragrafo.AddText(QuebrarPalavrasLongas(linhas[i]));
            }
        }

        /// <summary>
        /// Normaliza o texto vindo do banco: quebras de linha viram <c>\n</c>, tabulação vira espaço e caracteres de controle,
        /// de formatação invisível e surrogates órfãos saem (o MigraDoc não tem o que desenhar para eles).
        /// </summary>
        internal static string Limpar(string? texto)
        {
            if (string.IsNullOrEmpty(texto)) return "";

            var normalizado = texto.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');
            var resultado = new StringBuilder(normalizado.Length);
            for (var i = 0; i < normalizado.Length; i++)
            {
                var c = normalizado[i];
                if (char.IsHighSurrogate(c) && i + 1 < normalizado.Length && char.IsLowSurrogate(normalizado[i + 1]))
                {
                    resultado.Append(c).Append(normalizado[++i]);
                    continue;
                }

                if (char.IsSurrogate(c)) continue;
                if (c == '\n') { resultado.Append(c); continue; }

                var categoria = CharUnicodeInfo.GetUnicodeCategory(c);
                if (categoria is UnicodeCategory.Control or UnicodeCategory.Format) continue;

                resultado.Append(c);
            }

            return resultado.ToString();
        }

        // Palavra sem espaço maior que isso (nome de arquivo, observação colada) ganha pontos de quebra a cada trecho
        // deste tamanho; sem eles, o MigraDoc deixaria o texto vazar da célula por cima da coluna vizinha.
        private const int TamanhoMaximoPalavra = 25;

        /// <summary>Insere espaço de largura zero (U+200B) a cada <see cref="TamanhoMaximoPalavra"/> caracteres de uma palavra longa.</summary>
        private static string QuebrarPalavrasLongas(string texto)
        {
            var corrido = 0;
            StringBuilder? resultado = null;
            for (var i = 0; i < texto.Length; i++)
            {
                var c = texto[i];
                corrido = char.IsWhiteSpace(c) ? 0 : corrido + 1;
                if (corrido > TamanhoMaximoPalavra && !char.IsLowSurrogate(c))
                {
                    resultado ??= new StringBuilder(texto, 0, i, texto.Length + texto.Length / TamanhoMaximoPalavra);
                    resultado.Append('​');
                    corrido = 1;
                }

                resultado?.Append(c);
            }

            return resultado?.ToString() ?? texto;
        }
    }
}
