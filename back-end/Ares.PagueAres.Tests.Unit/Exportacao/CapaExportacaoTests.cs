using System.Globalization;
using System.Text;
using Ares.PagueAres.Application.Exportacao;
using Ares.PagueAres.Application.Exportacao.Capa;
using Ares.PagueAres.Domain.Enums;
using Ares.PagueAres.Domain.Exportacao;
using FluentAssertions;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Ares.PagueAres.Tests.Unit.Exportacao
{
    public class CapaExportacaoTests
    {
        private static readonly RodapeCapa Rodape =
            new(42, new DateTimeOffset(2026, 12, 8, 15, 30, 0, TimeSpan.FromHours(-3)), "horário de Brasília, UTC-03:00");

        private static AnexoExportacao Anexo(int idAnexo, int indice, int idTipoDocumento = 1, string tipoDocumento = "Nota Fiscal",
            string nome = "nota.pdf", int idTitulo = 123) =>
            new(idAnexo, TipoTituloExportacao.Solicitacao, idTitulo, CodigoTitulo.Formatar(TipoTituloExportacao.Solicitacao, idTitulo),
                idTipoDocumento, tipoDocumento, nome, new DateTime(2026, 11, 3, 10, 15, 0), indice);

        private static string Campo(ModeloCapa modelo, string rotulo) =>
            modelo.Blocos.OfType<SecaoCapa>().SelectMany(s => s.Campos).Single(c => c.Rotulo == rotulo).Valor;

        private static TabelaCapa? Tabela(ModeloCapa modelo, string titulo) =>
            modelo.Blocos.OfType<TabelaCapa>().SingleOrDefault(t => t.Titulo == titulo);

        private static PdfDocument AbrirPdf(byte[] pdf)
        {
            using var stream = new MemoryStream(pdf);
            return PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        }

        [Fact]
        public void NomeArquivo_CodigoDaSolicitacao_TemPrefixoECodigo()
        {
            CapaExportacao.NomeArquivo("SOL-000123").Should().Be("00-CAPA-SOL-000123.pdf");
        }

        [Fact]
        public void MontarSolicitacao_TrazCentroDeCustoProjetoEPcaDoRegistro()
        {
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with
            {
                CentroCusto = "CC-77", Projeto = "Projeto Alfa", Pca = "PCA-9"
            };

            var modelo = CapaExportacao.MontarSolicitacao(solicitacao, []);

            Campo(modelo, "Centro de custo").Should().Be("CC-77");
            Campo(modelo, "Projeto").Should().Be("Projeto Alfa");
            Campo(modelo, "PCA").Should().Be("PCA-9");
            modelo.Codigo.Should().Be("SOL-000123");
            modelo.Titulo.Should().Be("Solicitação de Pagamento");
        }

        [Fact]
        public void MontarSolicitacao_TrazOsDemaisCamposDaTela()
        {
            var modelo = CapaExportacao.MontarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), []);

            Campo(modelo, "Código").Should().Be("SOL-000123");
            Campo(modelo, "Solicitante").Should().Be("Maria Exemplo");
            Campo(modelo, "Área").Should().Be("Financeiro");
            Campo(modelo, "Tipo de solicitação").Should().Be("Pagamento a fornecedor");
            Campo(modelo, "Forma de pagamento").Should().Be("À vista");
            Campo(modelo, "Descrição do pagamento").Should().Be("Compra de material de escritório; teste");
            Campo(modelo, "Parceiro").Should().Be("Fornecedor Fictício Ltda");
            Campo(modelo, "Código do parceiro").Should().Be("F-001");
            Campo(modelo, "CNPJ/CPF").Should().Be("00.000.000/0000-00");
            Campo(modelo, "Banco").Should().Be("Banco Exemplo");
            Campo(modelo, "Agência").Should().Be("0001");
            Campo(modelo, "Conta").Should().Be("000123-4");
            Campo(modelo, "Gestor autorizador").Should().Be("Gestor Exemplo");

            var situacao = Tabela(modelo, "Situação da aprovação")!;
            situacao.Linhas.Should().BeEquivalentTo(new[]
            {
                new[] { "Gestor", "Autorizado", "" },
                new[] { "Financeiro", "Aguardando Autorização", "" },
                new[] { "Contabilidade", "Aguardando Lançamento", "" }
            }, o => o.WithStrictOrdering());
        }

        [Fact]
        public void MontarSolicitacao_AnexoDeAutorizacao_FicaForaDosArquivosAnexados()
        {
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with { TipoAutorizacao = 1 };
            var anexos = new[]
            {
                Anexo(10, 1, nome: "nota.pdf"),
                Anexo(11, 2, idTipoDocumento: 9, tipoDocumento: "Autorização", nome: "autorizacao.pdf"),
                Anexo(12, 3, idTipoDocumento: 4, tipoDocumento: "Boleto", nome: "boleto.pdf")
            };

            var modelo = CapaExportacao.MontarSolicitacao(solicitacao, anexos);

            Tabela(modelo, "Arquivos anexados")!.Linhas.Should().BeEquivalentTo(new[]
            {
                new[] { "DOC 1", "Nota Fiscal", "nota.pdf" },
                new[] { "DOC 3", "Boleto", "boleto.pdf" }
            }, o => o.WithStrictOrdering());
            Tabela(modelo, "Autorização anexada")!.Linhas.Should().BeEquivalentTo(new[]
            {
                new[] { "AUT 2", "Autorização", "autorizacao.pdf" }
            });
            Campo(modelo, "Tipo de autorização").Should().Be("Por Anexo");
        }

        [Theory]
        [InlineData(0)]
        [InlineData(2)]
        public void MontarSolicitacao_AutorizacaoQueNaoEPorAnexo_NaoTemTabelaDeAutorizacao(int tipoAutorizacao)
        {
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with { TipoAutorizacao = tipoAutorizacao };
            var anexos = new[] { Anexo(11, 1, idTipoDocumento: 9, tipoDocumento: "Autorização", nome: "autorizacao.pdf") };

            var modelo = CapaExportacao.MontarSolicitacao(solicitacao, anexos);

            Tabela(modelo, "Autorização anexada").Should().BeNull();
            Tabela(modelo, "Arquivos anexados")!.Linhas.Should().BeEmpty("a autorização nunca entra na lista de arquivos anexados");
        }

        [Fact]
        public void MontarSolicitacao_NumeraOsDocumentosPeloIndiceEmOrdem_EIgnoraAnexoDeOutroTitulo()
        {
            var anexos = new[]
            {
                Anexo(30, 3, nome: "c.pdf"),
                Anexo(10, 1, nome: "a.pdf"),
                Anexo(99, 1, nome: "de-outro-titulo.pdf", idTitulo: 124),
                Anexo(20, 2, nome: "b.pdf")
            };

            var modelo = CapaExportacao.MontarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), anexos);

            var linhas = Tabela(modelo, "Arquivos anexados")!.Linhas;
            linhas.Select(l => l[0]).Should().Equal("DOC 1", "DOC 2", "DOC 3");
            linhas.Select(l => l[2]).Should().Equal("a.pdf", "b.pdf", "c.pdf");
        }

        [Fact]
        public void MontarSolicitacao_SemAnexos_TabelaDeArquivosTemTextoDeVazia()
        {
            var modelo = CapaExportacao.MontarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), []);

            var arquivos = Tabela(modelo, "Arquivos anexados")!;
            arquivos.Linhas.Should().BeEmpty();
            arquivos.TextoSemLinhas.Should().Be("Nenhum arquivo anexado.");
        }

        [Fact]
        public void MontarSolicitacao_FormataValorEDatasNoPadraoBrasileiro_MesmoComOutraCulturaNoServidor()
        {
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with
            {
                Valor = 1234567.891m,
                DataSolicitacao = new DateTime(2026, 1, 5, 23, 59, 0),
                DataVencimento = new DateTime(2026, 11, 30),
                DataAprovacaoGestor = new DateTime(2026, 11, 2, 14, 5, 0),
                Parcelado = true,
                Parcelas = 3
            };

            var culturaOriginal = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

                var modelo = CapaExportacao.MontarSolicitacao(solicitacao, []);

                Campo(modelo, "Valor").Should().Be("R$ 1.234.567,89");
                Campo(modelo, "Data de emissão").Should().Be("05/01/2026");
                Campo(modelo, "Vencimento").Should().Be("30/11/2026");
                Campo(modelo, "Data de aprovação").Should().Be("02/11/2026 14:05");
                Campo(modelo, "Parcelado").Should().Be("Sim");
                Campo(modelo, "Quantidade de parcelas").Should().Be("3");
            }
            finally
            {
                CultureInfo.CurrentCulture = culturaOriginal;
            }
        }

        [Fact]
        public void MontarSolicitacao_CamposNulosOuVazios_SaemVaziosSemLancar()
        {
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with
            {
                Gestor = null,
                DataVencimento = null,
                DataAprovacaoGestor = null,
                Parcelado = null,
                Parcelas = null,
                CentroCusto = "",
                Projeto = "",
                Pca = "",
                Observacao = "",
                Descricao = ""
            };

            var modelo = CapaExportacao.MontarSolicitacao(solicitacao, []);

            foreach (var rotulo in new[]
            {
                "Gestor autorizador", "Vencimento", "Data de aprovação", "Parcelado", "Quantidade de parcelas",
                "Centro de custo", "Projeto", "PCA", "Observações", "Descrição do pagamento"
            })
            {
                Campo(modelo, rotulo).Should().BeEmpty($"o campo \"{rotulo}\" está vazio no registro");
            }

            Campo(modelo, "Valor").Should().Be("R$ 1.234,56");
            Campo(modelo, "Parcelado").Should().NotBeNull();
        }

        [Fact]
        public void MontarSolicitacao_ParceladoFalso_SaiComoNao()
        {
            var modelo = CapaExportacao.MontarSolicitacao(FonteExportacaoFalsa.Solicitacao(123) with { Parcelado = false }, []);

            Campo(modelo, "Parcelado").Should().Be("Não");
        }

        [Theory]
        [InlineData(1, "Por Anexo")]
        [InlineData(2, "Por Sistema")]
        [InlineData(0, "Código 0")]
        [InlineData(7, "Código 7")]
        public void TipoAutorizacao_Codigo_TemRotuloDoRelatorio(int codigo, string esperado)
        {
            RotulosExportacao.TipoAutorizacao(codigo).Should().Be(esperado);
        }

        [Fact]
        public void GerarSolicitacao_DevolvePdfValidoComFonteRobotoEmbutidaEMetadados()
        {
            var anexos = new[] { Anexo(10, 1), Anexo(11, 2, idTipoDocumento: 9, tipoDocumento: "Autorização", nome: "aut.pdf") };
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with { TipoAutorizacao = 1 };

            var pdf = CapaExportacao.GerarSolicitacao(solicitacao, anexos, Rodape);

            Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");

            using var documento = AbrirPdf(pdf);
            documento.PageCount.Should().BeGreaterThanOrEqualTo(1);
            documento.Info.Title.Should().Be("Solicitação de Pagamento");
            documento.Info.Author.Should().Be("PagueAres");

            // A data de criação é gravada como D:aaaaMMddHHmmss±HH'mm' no fuso do servidor; o instante tem de ser o de GeradoEm.
            var texto = Encoding.Latin1.GetString(pdf);
            var data = System.Text.RegularExpressions.Regex.Match(texto,
                @"/CreationDate\s*\(D:(\d{14})([+-])(\d{2})'(\d{2})'?\)");
            data.Success.Should().BeTrue("o PDF tem de trazer a data de criação com o deslocamento do fuso");
            var deslocamento = new TimeSpan(int.Parse(data.Groups[3].Value), int.Parse(data.Groups[4].Value), 0);
            var criacao = new DateTimeOffset(
                DateTime.ParseExact(data.Groups[1].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture),
                data.Groups[2].Value == "-" ? -deslocamento : deslocamento);
            criacao.Should().Be(Rodape.GeradoEm);

            // Os nomes das fontes ficam em texto puro no dicionário de fontes do PDF: Roboto (a fonte embutida) tem de
            // aparecer, e Arial (o padrão do MigraDoc, que no Linux não existe) não.
            texto.Should().Contain("Roboto");
            texto.Should().NotContain("Arial");
        }

        [Fact]
        public void GerarSolicitacao_TextoComEmojiCaracteresDeControleEPalavraLonga_GeraPdfSemExcecao()
        {
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with
            {
                Descricao = "Compra urgente \U0001F680\U0001F4B8 中文 ‮fdp.exe\u0007 fim",
                Observacao = "Linha 1\r\nLinha 2\rLinha 3\tcom tabulação \uD800 surrogate órfão",
                NomeParceiro = new string('X', 400),
                ObservacaoGestor = string.Join(" ", Enumerable.Repeat("observação longa do gestor", 400))
            };
            var anexos = new[] { Anexo(10, 1, nome: new string('n', 300) + ".pdf") };

            var pdf = CapaExportacao.GerarSolicitacao(solicitacao, anexos, Rodape);

            using var documento = AbrirPdf(pdf);
            documento.PageCount.Should().BeGreaterThanOrEqualTo(1);
        }

        [Fact]
        public void GerarSolicitacao_200Anexos_QuebraPaginaSemExcecao()
        {
            var anexos = Enumerable.Range(1, 200)
                .Select(i => Anexo(1000 + i, i, nome: $"comprovante de despesa número {i:000} do mês de novembro.pdf"))
                .ToList();

            var pdf = CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), anexos, Rodape);

            using var documento = AbrirPdf(pdf);
            documento.PageCount.Should().BeGreaterThan(1);
        }

        [Fact]
        public async Task GerarSolicitacao_OitoGeracoesEmParalelo_NaoLancam()
        {
            var resultados = new byte[8][];

            await Parallel.ForEachAsync(Enumerable.Range(0, 8), new ParallelOptions { MaxDegreeOfParallelism = 8 }, (i, _) =>
            {
                var solicitacao = FonteExportacaoFalsa.Solicitacao(100 + i);
                resultados[i] = CapaExportacao.GerarSolicitacao(solicitacao, [Anexo(10 + i, 1, idTitulo: 100 + i)], Rodape);
                return ValueTask.CompletedTask;
            });

            resultados.Should().OnlyContain(pdf => pdf.Length > 0 && Encoding.ASCII.GetString(pdf, 0, 5) == "%PDF-");
        }

        [Fact]
        public void GarantirRegistro_ChamadoDeNovo_MantemOMesmoResolvedor()
        {
            ResolvedorFontesCapa.GarantirRegistro();
            var primeiro = GlobalFontSettings.FontResolver;

            ResolvedorFontesCapa.GarantirRegistro();

            primeiro.Should().BeOfType<ResolvedorFontesCapa>();
            GlobalFontSettings.FontResolver.Should().BeSameAs(primeiro);
        }

        [Theory]
        [InlineData("Arial", false, false, "Roboto-Regular", false)]
        [InlineData("Times New Roman", true, false, "Roboto-Bold", false)]
        [InlineData("Roboto", false, true, "Roboto-Regular", true)]
        public void ResolveTypeface_QualquerFamilia_ResolveParaRoboto(string familia, bool negrito, bool italico, string face, bool simulaItalico)
        {
            ResolvedorFontesCapa.GarantirRegistro();
            var resolvedor = (ResolvedorFontesCapa)GlobalFontSettings.FontResolver!;

            var info = resolvedor.ResolveTypeface(familia, negrito, italico)!;

            info.FaceName.Should().Be(face);
            info.MustSimulateItalic.Should().Be(simulaItalico);
            info.MustSimulateBold.Should().BeFalse();
            resolvedor.GetFont(face).Should().NotBeNullOrEmpty();
        }
    }
}
