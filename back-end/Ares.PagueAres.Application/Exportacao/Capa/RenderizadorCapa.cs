using System.Globalization;
using System.Text;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Drawing;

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

        private const double TamanhoFonteNormal = 9;
        private const double TamanhoFonteTitulo = 13;
        private const double TamanhoFonteCodigo = 11;

        /// <summary>Recuo interno, à esquerda e à direita, das células das grades e tabelas (ver <see cref="NovaTabela"/>).</summary>
        private const double RecuoCelulaPt = 3;

        /// <summary>
        /// Recuo interno padrão de uma célula do MigraDoc (1,2 mm), usado na tabela sem bordas do cabeçalho, que não define o seu.
        /// </summary>
        private const double RecuoCelulaPadraoPt = 1.2 * 72 / 25.4;

        /// <summary>
        /// Largura do texto de um campo de linha inteira: a largura útil menos os recuos (3 pt de cada lado), a distância da
        /// borda ao texto (3 pt de cada lado) e a espessura das bordas (0,5 pt de cada lado).
        /// </summary>
        private static readonly double LarguraLinhaInteiraPt = Unit.FromMillimeter(LarguraUtilMm).Point - 2 * (3 + 3 + 0.5);

        /// <summary>
        /// Largura de glifo, em múltiplos do tamanho da fonte, que nenhum caractere dos alfabetos latino, grego e cirílico da
        /// Roboto passa (o mais largo, U+20AF em negrito, tem 1,32): palavra com até largura ÷ (tamanho × isto) caracteres
        /// cabe na linha com certeza, e só as maiores precisam ser medidas.
        /// </summary>
        private const double LarguraMaximaGlifoEm = 1.35;

        /// <summary>
        /// Campo de grade cujo texto, medido, passa desta quantidade de linhas na largura da célula sai como campo de linha
        /// inteira. Uma linha de tabela do MigraDoc não quebra de página: a parte que não cabe na página é desenhada abaixo da
        /// folha e se perde. A estimativa ignora a sobra do fim de cada linha, que no pior caso dobra a altura; 25 linhas
        /// estimadas dão no máximo cerca de 50 linhas reais (uns 530 pt), abaixo dos 742 pt do corpo de uma página A4.
        /// </summary>
        private const int MaximoLinhasEstimadasNaGrade = 25;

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
                        AdicionarTexto(paragrafo, p.Texto, Unit.FromMillimeter(LarguraUtilMm).Point, 8);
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
            normal.Font.Size = TamanhoFonteNormal;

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

            var largura = Unit.FromMillimeter(LarguraUtilMm / 2).Point - 2 * RecuoCelulaPadraoPt;

            var titulo = linha.Cells[1].AddParagraph();
            titulo.Format.Alignment = ParagraphAlignment.Right;
            titulo.Format.Font.Size = TamanhoFonteTitulo;
            titulo.Format.Font.Bold = true;
            AdicionarTexto(titulo, modelo.Titulo.ToUpper(CultureInfo.InvariantCulture), largura, TamanhoFonteTitulo, negrito: true);

            var codigo = linha.Cells[1].AddParagraph();
            codigo.Format.Alignment = ParagraphAlignment.Right;
            codigo.Format.Font.Size = TamanhoFonteCodigo;
            codigo.Format.Font.Bold = true;
            AdicionarTexto(codigo, modelo.Codigo, largura, TamanhoFonteCodigo, negrito: true);

            secao.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);
        }

        private static void Rodape(Section secao, RodapeCapa rodape)
        {
            var paragrafo = secao.Footers.Primary.AddParagraph();
            paragrafo.Style = EstiloRodape;
            var geradoEm = rodape.GeradoEm.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            AdicionarTexto(paragrafo, $"Exportação nº {rodape.IdExportacao} · gerada em {geradoEm} ({rodape.RotuloFuso}) · página ",
                Unit.FromMillimeter(LarguraUtilMm).Point, 7);
            paragrafo.AddPageField();
            paragrafo.AddText(" de ");
            paragrafo.AddNumPagesField();
        }

        private static void TituloBloco(Section secao, string titulo)
        {
            if (string.IsNullOrWhiteSpace(titulo)) return;

            var paragrafo = secao.AddParagraph();
            paragrafo.Style = EstiloTituloBloco;
            AdicionarTexto(paragrafo, titulo.ToUpper(CultureInfo.InvariantCulture), Unit.FromMillimeter(LarguraUtilMm).Point, 9.5, negrito: true);
        }

        /// <summary>
        /// Campos comuns em grade de <see cref="SecaoCapa.Colunas"/> colunas; um campo de linha inteira interrompe a grade
        /// e sai como parágrafo com borda, que pode quebrar de página (uma linha de tabela do MigraDoc não quebra). Campo de
        /// grade com texto alto demais para uma célula (ver <see cref="MaximoLinhasEstimadasNaGrade"/>) também sai como linha
        /// inteira, para que nenhum trecho fique abaixo do fim da página.
        /// </summary>
        private static void Secao(Section secao, SecaoCapa modelo)
        {
            TituloBloco(secao, modelo.Titulo);

            var colunas = Math.Max(1, modelo.Colunas);
            var larguraCelula = Unit.FromMillimeter(LarguraUtilMm / colunas).Point - 2 * RecuoCelulaPt;
            Table? grade = null;
            Row? linha = null;
            var coluna = 0;

            foreach (var campo in modelo.Campos)
            {
                if (campo.LinhaInteira || PodePassarDeUmaPagina(campo.Valor, larguraCelula))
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
                var rotulo = celula.AddParagraph();
                rotulo.Style = EstiloRotulo;
                AdicionarTexto(rotulo, campo.Rotulo, larguraCelula, 7);
                AdicionarTexto(celula.AddParagraph(), campo.Valor, larguraCelula);
            }
        }

        /// <summary>
        /// Diz se o texto, numa célula de grade de <paramref name="larguraPt"/>, pode passar de
        /// <see cref="MaximoLinhasEstimadasNaGrade"/> linhas. Cada linha do texto conta a largura medida dividida pela largura
        /// da célula (no mínimo 1). Texto curto nem é medido: o limite superior pela largura máxima de glifo já resolve.
        /// </summary>
        private static bool PodePassarDeUmaPagina(string? texto, double larguraPt)
        {
            var linhas = Limpar(texto).Split('\n');
            var caracteres = linhas.Sum(l => l.Length);
            if (caracteres * TamanhoFonteNormal * LarguraMaximaGlifoEm / larguraPt + linhas.Length <= MaximoLinhasEstimadasNaGrade)
            {
                return false;
            }

            var estimadas = 0;
            foreach (var linha in linhas)
            {
                estimadas += Math.Max(1, (int)Math.Ceiling(MedidorTextoCapa.Largura(linha, TamanhoFonteNormal, negrito: false) / larguraPt));
                if (estimadas > MaximoLinhasEstimadasNaGrade) return true;
            }

            return false;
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

            var rotulo = paragrafo.AddFormattedText(QuebrarPalavrasLongas(Limpar(campo.Rotulo), LarguraLinhaInteiraPt, 7, negrito: false));
            rotulo.Size = 7;
            rotulo.Color = CorRotulo;
            paragrafo.AddLineBreak();
            AdicionarTexto(paragrafo, campo.Valor, LarguraLinhaInteiraPt);
        }

        private static void Tabela(Section secao, TabelaCapa modelo)
        {
            TituloBloco(secao, modelo.Titulo);

            var quantidade = Math.Max(1, modelo.Cabecalhos.Count);
            var pesos = modelo.Larguras is { Count: > 0 } larguras && larguras.Count == quantidade && larguras.All(l => l > 0)
                ? larguras
                : Enumerable.Repeat(1d, quantidade).ToList();

            var tabela = NovaTabela(secao, pesos);
            var largurasTexto = Enumerable.Range(0, tabela.Columns.Count).Select(i => tabela.Columns[i].Width.Point - 2 * RecuoCelulaPt).ToList();

            var cabecalho = tabela.AddRow();
            cabecalho.HeadingFormat = true;
            cabecalho.Shading.Color = CorCabecalho;
            cabecalho.Format.Font.Bold = true;
            for (var i = 0; i < modelo.Cabecalhos.Count; i++)
            {
                var titulo = cabecalho.Cells[i].AddParagraph();
                AlinharSeNecessario(titulo, modelo, i);
                AdicionarTexto(titulo, modelo.Cabecalhos[i], largurasTexto[i], negrito: true);
            }

            if (modelo.Linhas.Count == 0)
            {
                if (modelo.TextoSemLinhas is not null)
                {
                    var vazia = tabela.AddRow();
                    vazia.Cells[0].MergeRight = quantidade - 1;
                    var paragrafo = vazia.Cells[0].AddParagraph();
                    paragrafo.Format.Font.Italic = true;
                    AdicionarTexto(paragrafo, modelo.TextoSemLinhas, Unit.FromMillimeter(LarguraUtilMm).Point - 2 * RecuoCelulaPt);
                }

                return;
            }

            for (var numero = 0; numero < modelo.Linhas.Count; numero++)
            {
                var valores = modelo.Linhas[numero];
                var linha = tabela.AddRow();
                var negrito = modelo.LinhasEmNegrito?.Contains(numero) == true;
                if (negrito) linha.Format.Font.Bold = true;

                for (var i = 0; i < quantidade && i < valores.Count; i++)
                {
                    var celula = linha.Cells[i].AddParagraph();
                    AlinharSeNecessario(celula, modelo, i);
                    AdicionarTexto(celula, valores[i], largurasTexto[i], negrito: negrito);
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
            tabela.LeftPadding = Unit.FromPoint(RecuoCelulaPt);
            tabela.RightPadding = Unit.FromPoint(RecuoCelulaPt);

            var total = pesos.Sum();
            foreach (var peso in pesos)
            {
                tabela.AddColumn(Unit.FromMillimeter(LarguraUtilMm * peso / total));
            }

            return tabela;
        }

        /// <summary>
        /// Acrescenta o texto ao parágrafo, com as quebras de linha do texto original como quebras de linha do PDF.
        /// <paramref name="larguraPt"/> é a largura disponível para o texto (a da coluna, sem os recuos), usada para quebrar
        /// as palavras que não cabem nela (ver <see cref="QuebrarPalavrasLongas"/>).
        /// </summary>
        private static void AdicionarTexto(Paragraph paragrafo, string? texto, double larguraPt,
            double tamanhoFonte = TamanhoFonteNormal, bool negrito = false)
        {
            var linhas = Limpar(texto).Split('\n');
            for (var i = 0; i < linhas.Length; i++)
            {
                if (i > 0) paragrafo.AddLineBreak();
                if (linhas[i].Length > 0) paragrafo.AddText(QuebrarPalavrasLongas(linhas[i], larguraPt, tamanhoFonte, negrito));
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

        /// <summary>
        /// Insere espaço de largura zero (<c>'\u200B'</c>, ponto de quebra que o MigraDoc respeita e não desenha) entre os
        /// caracteres de cada palavra mais larga que <paramref name="larguraPt"/>. Sem isso, o MigraDoc não quebra a palavra
        /// e ela vaza da célula por cima da coluna vizinha (nome de arquivo, código ou observação colada sem espaço). Com um
        /// ponto de quebra entre cada caractere, o MigraDoc enche cada linha até a largura da coluna, seja ela qual for. As
        /// palavras que cabem na linha não mudam: continuam inteiras, passando para a linha seguinte quando preciso.
        /// </summary>
        private static string QuebrarPalavrasLongas(string texto, double larguraPt, double tamanhoFonte, bool negrito)
        {
            // Palavra com até este número de caracteres cabe com certeza; só as maiores são medidas.
            var cabeSemMedir = Math.Max(1, (int)(larguraPt / (tamanhoFonte * LarguraMaximaGlifoEm)));

            StringBuilder? resultado = null;
            var inicio = 0;
            for (var i = 0; i <= texto.Length; i++)
            {
                if (i < texto.Length && !char.IsWhiteSpace(texto[i])) continue;

                var tamanho = i - inicio;
                if (tamanho > cabeSemMedir && MedidorTextoCapa.Largura(texto.Substring(inicio, tamanho), tamanhoFonte, negrito) > larguraPt)
                {
                    resultado ??= new StringBuilder(texto, 0, inicio, texto.Length * 2);
                    for (var j = inicio; j < i; j++)
                    {
                        if (j > inicio && PodeQuebrarAntes(texto[j])) resultado.Append('\u200B');
                        resultado.Append(texto[j]);
                    }
                }
                else
                {
                    resultado?.Append(texto, inicio, tamanho);
                }

                if (i < texto.Length) resultado?.Append(texto[i]);
                inicio = i + 1;
            }

            return resultado?.ToString() ?? texto;
        }

        /// <summary>
        /// Não separa um par de surrogates (emoji e outros caracteres fora do plano básico) nem uma marca combinante da letra
        /// que ela acentua.
        /// </summary>
        private static bool PodeQuebrarAntes(char c) =>
            !char.IsLowSurrogate(c) &&
            CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark);
    }

    /// <summary>
    /// Mede a largura de um texto na Roboto embutida com as mesmas métricas que o MigraDoc usa para quebrar as linhas. Só é
    /// chamado para palavras longas e campos de grade grandes, então o custo some no caso comum.
    /// </summary>
    internal static class MedidorTextoCapa
    {
        // O contexto de medida do PDFsharp não é seguro entre threads; cada thread (job de exportação, teste) tem o seu.
        [ThreadStatic] private static XGraphics? _contexto;

        public static double Largura(string texto, double tamanhoFonte, bool negrito)
        {
            if (texto.Length == 0) return 0;

            ResolvedorFontesCapa.GarantirRegistro();
            _contexto ??= XGraphics.CreateMeasureContext(new XSize(1000, 1000), XGraphicsUnit.Point, XPageDirection.Downwards);
            var fonte = new XFont(ResolvedorFontesCapa.Familia, tamanhoFonte, negrito ? XFontStyleEx.Bold : XFontStyleEx.Regular);
            return _contexto.MeasureString(texto, fonte).Width;
        }
    }
}
