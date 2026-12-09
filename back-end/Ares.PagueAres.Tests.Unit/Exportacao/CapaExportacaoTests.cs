using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ares.PagueAres.Application.Exportacao;
using Ares.PagueAres.Application.Exportacao.Capa;
using Ares.PagueAres.Domain.Enums;
using Ares.PagueAres.Domain.Exportacao;
using FluentAssertions;
using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using UglyToad.PdfPig.Content;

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
        public void MontarSolicitacao_AutorizacaoQueNaoEPorAnexo_AnexoDeAutorizacaoEntraNosArquivosAnexados(int tipoAutorizacao)
        {
            var solicitacao = FonteExportacaoFalsa.Solicitacao(123) with { TipoAutorizacao = tipoAutorizacao };
            var anexos = new[]
            {
                Anexo(10, 1, nome: "nota.pdf"),
                Anexo(11, 2, idTipoDocumento: 9, tipoDocumento: "Autorização", nome: "autorizacao.pdf")
            };

            var modelo = CapaExportacao.MontarSolicitacao(solicitacao, anexos);

            Tabela(modelo, "Autorização anexada").Should().BeNull();
            Tabela(modelo, "Arquivos anexados")!.Linhas.Should().BeEquivalentTo(new[]
            {
                new[] { "DOC 1", "Nota Fiscal", "nota.pdf" },
                new[] { "DOC 2", "Autorização", "autorizacao.pdf" }
            }, o => o.WithStrictOrdering(), "sem a tabela de autorização, o anexo de autorização não pode sumir da capa");
        }

        [Fact]
        public void MontarSolicitacao_NumeraOsDocumentosPeloIndiceEmOrdem_EIgnoraAnexoDeOutroTitulo()
        {
            // Ids em ordem inversa aos índices (30→1, 20→2, 10→3) e entrada fora de ordem: só a ordenação pelo Indice dá a, b, c.
            var anexos = new[]
            {
                Anexo(20, 2, nome: "b.pdf"),
                Anexo(10, 3, nome: "c.pdf"),
                Anexo(99, 1, nome: "de-outro-titulo.pdf", idTitulo: 124),
                Anexo(30, 1, nome: "a.pdf")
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

        // ---- Capa do RDDV ----

        private static DespesaRddvExportacao Despesa(int id, int codigoTipo, decimal valor, int idRddv = 45, int dia = 21) =>
            FonteExportacaoFalsa.Despesa(id, idRddv) with
            {
                DataDespesa = new DateTime(2026, 10, dia),
                CodigoTipoDespesa = codigoTipo,
                TipoDespesa = RotulosExportacao.TipoDespesa(codigoTipo),
                Valor = valor
            };

        private static string Resumo(ModeloCapa modelo, string item) =>
            Tabela(modelo, "Resumo")!.Linhas.Single(l => l[0] == item)[1];

        private static bool TemLinhaNoResumo(ModeloCapa modelo, string item) =>
            Tabela(modelo, "Resumo")!.Linhas.Any(l => l[0] == item);

        [Fact]
        public void MontarRddv_TrazCentroDeCustoProjetoEPcaDoRegistro()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with { CentroCusto = "CC-88", Projeto = "Projeto Beta", Pca = "PCA-7" };

            var modelo = CapaExportacao.MontarRddv(rddv, []);

            Campo(modelo, "Centro de custo").Should().Be("CC-88");
            Campo(modelo, "Projeto").Should().Be("Projeto Beta");
            Campo(modelo, "PCA").Should().Be("PCA-7");
            modelo.Codigo.Should().Be("RDDV-000045");
            modelo.Titulo.Should().Be("RDDV - Relatório de Despesas de Viagem");
        }

        [Fact]
        public void MontarRddv_TrazOsDemaisCamposDaTela()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                DataVencimento = new DateTime(2026, 11, 15),
                Moeda = "Real"
            };

            var modelo = CapaExportacao.MontarRddv(rddv, []);

            Campo(modelo, "Código").Should().Be("RDDV-000045");
            Campo(modelo, "Funcionário").Should().Be("João Exemplo");
            Campo(modelo, "CPF").Should().Be("000.000.000-00");
            Campo(modelo, "Local").Should().Be("Cidade Exemplo");
            Campo(modelo, "Finalidade").Should().Be("Visita a cliente fictício");
            Campo(modelo, "Departamento").Should().Be("Comercial");
            Campo(modelo, "Tipo de relatório").Should().Be("Prestação de Contas");
            Campo(modelo, "Moeda").Should().Be("Real");
            Campo(modelo, "Data de emissão").Should().Be("23/10/2026");
            Campo(modelo, "Vencimento").Should().Be("15/11/2026");
            Campo(modelo, "Período de viagem").Should().Be("20/10/2026 a 22/10/2026");
            Campo(modelo, "Observações").Should().Be("Linha 1\nLinha 2");
            Campo(modelo, "Banco").Should().Be("Banco Exemplo");
            Campo(modelo, "Agência").Should().Be("0002");
            Campo(modelo, "Conta").Should().Be("000456-7");
        }

        [Theory]
        [InlineData(1, "Por Anexo")]
        [InlineData(2, "Gestor Exemplo")]
        [InlineData(0, "Gestor Exemplo")]
        public void MontarRddv_Aprovador_PorAnexoOuNomeDoGestor(int tipoAutorizacao, string esperado)
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with { TipoAutorizacao = tipoAutorizacao };

            Campo(CapaExportacao.MontarRddv(rddv, []), "Aprovador").Should().Be(esperado);
        }

        [Fact]
        public void MontarRddv_SemGestor_AprovadorSaiVazio()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with { Gestor = null, TipoAutorizacao = 2 };

            Campo(CapaExportacao.MontarRddv(rddv, []), "Aprovador").Should().BeEmpty();
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(1, false)]
        [InlineData(2, true)]
        [InlineData(4, true)]
        public void MontarRddv_SaldoCartaoVtm_SoApareceComTipoDeViagemMaiorQueUm(int idTipoViagem, bool aparece)
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with { IdTipoViagem = idTipoViagem };

            TemLinhaNoResumo(CapaExportacao.MontarRddv(rddv, []), "Saldo Cartão VTM").Should().Be(aparece);
        }

        [Fact]
        public void MontarRddv_VariasCategoriasAdiantamentoESaldoVtm_CalculaDiariaSubtotalETotalComoATela()
        {
            // Valores calculados à mão pela regra de rddv-report.component.ts (totalDiaria, subTotal, totalAdiantamento,
            // totalVtm, totalAres), moeda Real:
            //   Diária        = ValorDiaria 150,00 × Diarias 2,5                                   =   375,00
            //   Alimentação   = 100,50 + 49,50                                                     =   150,00
            //   Hospedagem    = 800,00 | Passagens = 1.200,25 | Táxi = 35,75 | Outros = 20,00
            //   Código 99 (fora de 1 a 12) = 10,00: não aparece em nenhuma categoria, mas entra no subtotal
            //   Subtotal      = (150,00 + 800,00 + 1.200,25 + 35,75 + 20,00 + 10,00) + 375,00 = 2.216,00 + 375,00 = 2.591,00
            //   Adiantamento  = 500,00 (Adiantamento marcado)
            //   Saldo VTM     = 120,00 (Adiantamento marcado e tipo de viagem 2 > 1)
            //   Total         = (2.591,00 - 500,00) + 120,00                                        = 2.211,00
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                Moeda = "Real",
                DiariaViagem = true,
                Diarias = 2.5m,
                ValorDiaria = 150m,
                Adiantamento = true,
                ValorAdiantamento = 500m,
                SaldoCartaoVtm = 120m,
                IdTipoViagem = 2
            };
            var despesas = new[]
            {
                Despesa(1, 1, 100.50m), Despesa(2, 2, 800m), Despesa(3, 3, 1200.25m), Despesa(4, 1, 49.50m),
                Despesa(5, 4, 35.75m), Despesa(6, 12, 20m), Despesa(7, 99, 10m)
            };

            var modelo = CapaExportacao.MontarRddv(rddv, despesas);

            Resumo(modelo, "Diária").Should().Be("R$ 375,00");
            Resumo(modelo, "Alimentação").Should().Be("R$ 150,00");
            Resumo(modelo, "Hospedagem").Should().Be("R$ 800,00");
            Resumo(modelo, "Passagens").Should().Be("R$ 1.200,25");
            Resumo(modelo, "Táxi").Should().Be("R$ 35,75");
            Resumo(modelo, "Outros").Should().Be("R$ 20,00");
            Resumo(modelo, "Subtotal").Should().Be("R$ 2.591,00");
            Resumo(modelo, "Adiantamento Recebido").Should().Be("R$ 500,00");
            Resumo(modelo, "Saldo Cartão VTM").Should().Be("R$ 120,00");
            Resumo(modelo, "Total").Should().Be("R$ 2.211,00");
        }

        [Fact]
        public void MontarRddv_Resumo_TemAsDozeCategoriasInclusiveAsZeradasNaOrdemDaTela()
        {
            var modelo = CapaExportacao.MontarRddv(FonteExportacaoFalsa.Rddv(45) with { Moeda = "Real" }, [Despesa(1, 6, 10m)]);

            Tabela(modelo, "Resumo")!.Linhas.Select(l => l[0]).Should().Equal(
                "Diária", "Alimentação", "Hospedagem", "Passagens", "Táxi", "Kilometragem", "Estacionamento", "Pedágio",
                "Combustível", "Aluguel de Automóveis", "Comunicações", "Bagagens", "Outros",
                "Subtotal", "Adiantamento Recebido", "Total");
            Resumo(modelo, "Estacionamento").Should().Be("R$ 10,00");
            Resumo(modelo, "Pedágio").Should().Be("R$ 0,00");
        }

        [Fact]
        public void MontarRddv_AgrupaDespesasPeloCodigoDoTipo_EIgnoraDespesaDeOutroRddv()
        {
            var despesas = new[]
            {
                Despesa(1, 2, 300m), Despesa(2, 2, 200.10m), Despesa(3, 8, 90m),
                Despesa(4, 2, 5000m, idRddv: 46)
            };

            var modelo = CapaExportacao.MontarRddv(FonteExportacaoFalsa.Rddv(45) with { DiariaViagem = false }, despesas);

            Resumo(modelo, "Hospedagem").Should().Be("R$ 500,10");
            Resumo(modelo, "Combustível").Should().Be("R$ 90,00");
            Resumo(modelo, "Subtotal").Should().Be("R$ 590,10");
            Tabela(modelo, "Despesas")!.Linhas.Should().HaveCount(3);
        }

        [Fact]
        public void MontarRddv_TabelaDeDespesas_MantemAOrdemRecebidaEFormataDataTipoEValor()
        {
            var despesas = new[]
            {
                Despesa(9, 3, 1200.5m, dia: 22), Despesa(8, 1, 37.9m, dia: 20)
            };

            var modelo = CapaExportacao.MontarRddv(FonteExportacaoFalsa.Rddv(45) with { Moeda = "Dólar" }, despesas);

            var tabela = Tabela(modelo, "Despesas")!;
            tabela.Cabecalhos.Should().Equal("Data", "Tipo", "Valor");
            tabela.Linhas.Should().BeEquivalentTo(new[]
            {
                new[] { "22/10/2026", "Passagens", "US$ 1.200,50" },
                new[] { "20/10/2026", "Alimentação", "US$ 37,90" }
            }, o => o.WithStrictOrdering());
        }

        [Fact]
        public void MontarRddv_SemDespesas_TabelaVaziaComTextoEResumoZeradoSemLancar()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with { DiariaViagem = false };

            var modelo = CapaExportacao.MontarRddv(rddv, []);

            var despesas = Tabela(modelo, "Despesas")!;
            despesas.Linhas.Should().BeEmpty();
            despesas.TextoSemLinhas.Should().Be("Nenhuma despesa lançada.");
            Resumo(modelo, "Subtotal").Should().Be("R$ 0,00");
            Resumo(modelo, "Total").Should().Be("R$ 0,00");
        }

        [Theory]
        [InlineData(true, 2.5, 150, "R$ 375,00")]
        [InlineData(false, 2.5, 150, "R$ 0,00")]
        [InlineData(null, 2.5, 150, "R$ 0,00")]
        [InlineData(true, null, 150, "R$ 0,00")]
        [InlineData(true, -2.0, 150, "R$ 0,00")]
        [InlineData(true, 2.0, -150, "R$ 0,00")]
        public void MontarRddv_Diaria_SegueARegraDaTela(bool? diariaViagem, double? diarias, double valorDiaria, string esperado)
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                Moeda = "Real",
                DiariaViagem = diariaViagem,
                Diarias = diarias is null ? null : (decimal)diarias.Value,
                ValorDiaria = (decimal)valorDiaria
            };

            Resumo(CapaExportacao.MontarRddv(rddv, []), "Diária").Should().Be(esperado);
        }

        [Fact]
        public void MontarRddv_AdiantamentoDesmarcado_IgnoraValorGravadoDeAdiantamentoESaldoVtm()
        {
            // A tela só soma o adiantamento e o saldo VTM com "Adiantamento" marcado, mesmo com valor gravado.
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                Moeda = "Real",
                DiariaViagem = false,
                Adiantamento = false,
                ValorAdiantamento = 300m,
                SaldoCartaoVtm = 80m,
                IdTipoViagem = 2
            };

            var modelo = CapaExportacao.MontarRddv(rddv, [Despesa(1, 1, 100m)]);

            Resumo(modelo, "Adiantamento Recebido").Should().Be("R$ 0,00");
            Resumo(modelo, "Saldo Cartão VTM").Should().Be("R$ 0,00");
            Resumo(modelo, "Total").Should().Be("R$ 100,00");
        }

        [Fact]
        public void MontarRddv_AdiantamentoMaiorQueSubtotal_TotalSaiNegativo()
        {
            // 100,00 - 300,00 + 0 = -200,00: a tela não limita o total em zero.
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                Moeda = "Real", DiariaViagem = false, Adiantamento = true, ValorAdiantamento = 300m, IdTipoViagem = 1
            };

            Resumo(CapaExportacao.MontarRddv(rddv, [Despesa(1, 1, 100m)]), "Total").Should().Be("R$ -200,00");
        }

        [Theory]
        [InlineData("Real", "R$ 10,00")]
        [InlineData("Dólar", "US$ 10,00")]
        [InlineData("Euro", "€ 10,00")]
        [InlineData("euro", "€ 10,00")]
        [InlineData("BRL", "R$ 10,00")]
        [InlineData("Libra", "10,00")]
        [InlineData("", "10,00")]
        public void MontarRddv_ValoresSaemNaMoedaDoRddv(string moeda, string esperado)
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with { Moeda = moeda, DiariaViagem = false };

            var modelo = CapaExportacao.MontarRddv(rddv, [Despesa(1, 1, 10m)]);

            Tabela(modelo, "Despesas")!.Linhas.Single()[2].Should().Be(esperado);
            Resumo(modelo, "Subtotal").Should().Be(esperado);
        }

        [Fact]
        public void MontarRddv_CamposNulosOuVazios_SaemVaziosSemLancar()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                Gestor = null, DataInicio = null, DataFim = null, DataVencimento = null, DiariaViagem = null, Diarias = null,
                Adiantamento = null, CentroCusto = "", Projeto = "", Pca = "", Observacao = "", Finalidade = "", Banco = "",
                TotalDespesas = null
            };

            var modelo = CapaExportacao.MontarRddv(rddv, []);

            foreach (var rotulo in new[]
            {
                "Aprovador", "Período de viagem", "Vencimento", "Centro de custo", "Projeto", "PCA", "Observações", "Finalidade", "Banco"
            })
            {
                Campo(modelo, rotulo).Should().BeEmpty($"o campo \"{rotulo}\" está vazio no registro");
            }
        }

        [Fact]
        public void MontarRddv_TrazAsNotasFixasDoRodapeDoRelatorio()
        {
            var modelo = CapaExportacao.MontarRddv(FonteExportacaoFalsa.Rddv(45), []);

            var paragrafos = modelo.Blocos.OfType<ParagrafoCapa>().Select(p => p.Texto).ToList();
            paragrafos.Should().HaveCount(7);
            paragrafos[0].Should().Be("Notas:");
            paragrafos.Should().Contain(p => p.Contains("obrigatório apresentar todos os comprovantes"));
            paragrafos.Should().Contain(p => p.Contains("\"Outros\" deverão ser detalhadas"));
        }

        [Fact]
        public void GerarRddv_DevolvePdfValidoComFonteRobotoEmbutidaEMetadados()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                Moeda = "Euro", Adiantamento = true, ValorAdiantamento = 100m, SaldoCartaoVtm = 50m, IdTipoViagem = 4, TipoAutorizacao = 1
            };

            var pdf = CapaExportacao.GerarRddv(rddv, [Despesa(1, 1, 437.70m), Despesa(2, 3, 900m)], Rodape);

            Encoding.ASCII.GetString(pdf, 0, 5).Should().Be("%PDF-");
            using var documento = AbrirPdf(pdf);
            documento.PageCount.Should().BeGreaterThanOrEqualTo(1);
            documento.Info.Title.Should().Be("RDDV - Relatório de Despesas de Viagem");
            documento.Info.Author.Should().Be("PagueAres");

            var texto = Encoding.Latin1.GetString(pdf);
            texto.Should().Contain("Roboto");
            texto.Should().NotContain("Arial");
        }

        [Fact]
        public void GerarRddv_SemDespesasETextoComEmoji_GeraPdfSemExcecao()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                Finalidade = "Visita \U0001F680 中文 " + new string('F', 300),
                Observacao = "Linha 1\r\nLinha 2\u0007 \uD800 órfão"
            };

            using var documento = AbrirPdf(CapaExportacao.GerarRddv(rddv, [], Rodape));

            documento.PageCount.Should().BeGreaterThanOrEqualTo(1);
        }

        [Fact]
        public void GerarRddv_300Despesas_QuebraPaginaSemExcecao()
        {
            var despesas = Enumerable.Range(1, 300).Select(i => Despesa(i, 1 + i % 12, i)).ToList();

            using var documento = AbrirPdf(CapaExportacao.GerarRddv(FonteExportacaoFalsa.Rddv(45), despesas, Rodape));

            documento.PageCount.Should().BeGreaterThan(1);
        }

        // ---- Quebra de página: o resumo do RDDV não se divide ----

        /// <summary>
        /// Páginas (a partir de 1) em que o MigraDoc pôs linhas da tabela cuja primeira coluna do cabeçalho é
        /// <paramref name="primeiroCabecalho"/>. Uma tabela dividida entre páginas aparece em mais de uma.
        /// </summary>
        private static List<int> PaginasDaTabela(ModeloCapa modelo, string primeiroCabecalho)
        {
            var documento = RenderizadorCapa.MontarDocumento(modelo, Rodape);
            var renderizador = new DocumentRenderer(documento);
            renderizador.PrepareDocument();

            var tabela = documento.LastSection.Elements.OfType<MigraDoc.DocumentObjectModel.Tables.Table>().Single(t =>
                string.Concat(t.Rows[0].Cells[0].Elements.OfType<Paragraph>().SelectMany(p => p.Elements.OfType<MigraDoc.DocumentObjectModel.Text>())
                    .Select(texto => texto.Content)) == primeiroCabecalho);

            var paginas = new List<int>();
            for (var pagina = 1; pagina <= renderizador.FormattedDocument!.PageCount; pagina++)
            {
                if (renderizador.GetRenderInfoFromPage(pagina)!.Any(info => ReferenceEquals(info.DocumentObject, tabela)))
                {
                    paginas.Add(pagina);
                }
            }

            return paginas;
        }

        /// <summary>O RDDV do PDF de exemplo em que a linha Total do resumo ficou sozinha no topo da segunda página.</summary>
        private static (RddvExportacao Rddv, List<DespesaRddvExportacao> Despesas) RddvDoExemploComTotalSolto()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with
            {
                NomeFuncionario = "João Exemplo da Silva Sauro",
                Finalidade = "Visita a cliente fictício para apresentação da proposta comercial e reunião de alinhamento do projeto.",
                TipoViagem = "Internacional", LocalViagem = "Lisboa, Portugal",
                DataInicio = new DateTime(2026, 10, 20), DataFim = new DateTime(2026, 10, 27), DataVencimento = new DateTime(2026, 11, 15),
                Moeda = "Euro", DiariaViagem = true, Diarias = 7m, ValorDiaria = 80m, Adiantamento = true, ValorAdiantamento = 1500m,
                SaldoCartaoVtm = 250m, TipoAutorizacao = 2, IdTipoViagem = 3,
                Observacao = "Trajeto do veículo próprio: aeroporto, hotel e cliente.\nJantar com três pessoas: A, B e C."
            };
            var despesas = new[] { (20, 3, 1450.90m), (20, 1, 32.50m), (21, 2, 420m), (21, 1, 48.75m), (22, 4, 35.40m),
                    (23, 1, 61.20m), (24, 8, 90m), (25, 10, 25m), (26, 12, 17.80m), (27, 4, 41.10m) }
                .Select((d, i) => Despesa(i + 1, d.Item2, d.Item3, dia: d.Item1)).ToList();
            return (rddv, despesas);
        }

        [Fact]
        public void MontarRddv_OResumoPedeParaFicarJuntoEAsDemaisTabelasNao()
        {
            var modelo = CapaExportacao.MontarRddv(FonteExportacaoFalsa.Rddv(45), [Despesa(1, 1, 10m)]);

            modelo.Blocos.OfType<TabelaCapa>().Should().ContainSingle(t => t.ManterJunta).Which.Titulo.Should().Be("Resumo");
        }

        [Fact]
        public void MontarSolicitacao_NenhumaTabelaPedeParaFicarJunta_ALayoutDaSolicitacaoNaoMuda()
        {
            var modelo = CapaExportacao.MontarSolicitacao(FonteExportacaoFalsa.Solicitacao(123) with { TipoAutorizacao = 1 },
                [Anexo(1, 1), Anexo(2, 2, idTipoDocumento: 9, tipoDocumento: "Autorização")]);

            modelo.Blocos.OfType<TabelaCapa>().Should().HaveCountGreaterThan(1).And.OnlyContain(t => !t.ManterJunta);
        }

        [Fact]
        public void Renderizar_RddvDoExemploComTotalSolto_ResumoFicaInteiroNaMesmaPagina()
        {
            var (rddv, despesas) = RddvDoExemploComTotalSolto();

            var paginas = PaginasDaTabela(CapaExportacao.MontarRddv(rddv, despesas), "Item");

            paginas.Should().HaveCount(1, "o resumo não pode ser dividido: a linha Total não fica sozinha no topo de outra página");
        }

        /// <summary>
        /// Varre quantidades de despesas de 0 a 95 (mais de duas páginas de despesas): a posição do resumo na página muda a cada
        /// despesa, então passa por todos os pontos em que ele cairia atravessando o fim da página. Em nenhum deles o resumo
        /// se divide, nem a linha Total fica sozinha.
        /// </summary>
        [Fact]
        public void Renderizar_RddvComQualquerQuantidadeDeDespesas_ResumoNuncaSeDivideEntrePaginas()
        {
            var rddv = FonteExportacaoFalsa.Rddv(45) with { Adiantamento = true, ValorAdiantamento = 100m, SaldoCartaoVtm = 50m, IdTipoViagem = 2 };
            var divididos = new List<string>();

            for (var quantidade = 0; quantidade <= 95; quantidade++)
            {
                var despesas = Enumerable.Range(1, quantidade).Select(i => Despesa(i, 1 + i % 12, i)).ToList();

                var paginas = PaginasDaTabela(CapaExportacao.MontarRddv(rddv, despesas), "Item");
                if (paginas.Count != 1)
                {
                    divididos.Add($"{quantidade} despesas: resumo nas páginas {string.Join(", ", paginas)}");
                }
            }

            divididos.Should().BeEmpty();
        }

        // ---- Texto do PDF: nada vaza da célula, nada se perde, nada vira quadrado ----

        /// <summary>
        /// Letras visíveis de todas as páginas do PDF, na ordem do conteúdo, com a posição de cada uma (em pontos). Letra
        /// desenhada fora da folha (o MigraDoc continua a desenhar uma linha de tabela mais alta que a página abaixo da borda
        /// inferior) não aparece nem na tela nem na impressão, e por isso fica de fora.
        /// </summary>
        private static List<Letter> Letras(byte[] pdf)
        {
            using var documento = UglyToad.PdfPig.PdfDocument.Open(pdf);
            return documento.GetPages()
                .SelectMany(p => p.Letters.Where(l =>
                    l.StartBaseLine.X >= 0 && l.EndBaseLine.X <= p.Width && l.StartBaseLine.Y >= 0 && l.StartBaseLine.Y <= p.Height))
                .ToList();
        }

        /// <summary>
        /// Texto do PDF sem espaços, quebras e os espaços de largura zero que o renderizador insere nas palavras longas: o que
        /// importa é a sequência de letras desenhadas.
        /// </summary>
        private static string TextoExtraido(byte[] pdf) =>
            Regex.Replace(string.Concat(Letras(pdf).Select(l => l.Value)), @"[\s\u200B]", "");

        private static double Pontos(double milimetros) => milimetros * 72 / 25.4;

        /// <summary>
        /// Cada cenário põe uma palavra de 60 letras W (a letra mais larga da Roboto, sem espaço) numa célula estreita e devolve
        /// o PDF e as bordas esquerda e direita da célula, em milímetros. A página A4 tem margem de 15 mm e largura útil de
        /// 180 mm; a grade divide a largura útil em colunas iguais e a tabela de anexos, pelos pesos 1, 2,2 e 6.
        /// </summary>
        private static (byte[] Pdf, double EsquerdaMm, double DireitaMm) CenarioPalavraLonga(string cenario)
        {
            var palavra = new string('W', 60);
            return cenario switch
            {
                // "Parceiro" ocupa a linha inteira; depois vêm Código do parceiro, CNPJ/CPF e Banco (terceira de 5 colunas de 36 mm).
                "banco-grade-5" => (CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(123) with { Banco = palavra }, [], Rodape),
                    15 + 2 * 36, 15 + 3 * 36),
                // Código, Valor, Vencimento, Data de emissão, Solicitante e Área (segunda de 4 colunas de 45 mm, na segunda linha).
                "area-grade-4" => (CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(123) with { Departamento = palavra }, [], Rodape),
                    15 + 45, 15 + 90),
                // Coluna "Documento" da tabela de anexos (peso 2,2 de 9,2: cerca de 43 mm).
                "documento-tabela" => (CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), [Anexo(10, 1, tipoDocumento: palavra)], Rodape),
                    15 + 180 * 1 / 9.2, 15 + 180 * 3.2 / 9.2),
                // Código, Funcionário, CPF, Local e Departamento (segunda de 3 colunas de 60 mm, na segunda linha).
                "departamento-rddv-grade-3" => (CapaExportacao.GerarRddv(FonteExportacaoFalsa.Rddv(45) with { Departamento = palavra }, [], Rodape),
                    15 + 60, 15 + 120),
                _ => throw new ArgumentOutOfRangeException(nameof(cenario), cenario, null)
            };
        }

        [Theory]
        [InlineData("banco-grade-5")]
        [InlineData("area-grade-4")]
        [InlineData("documento-tabela")]
        [InlineData("departamento-rddv-grade-3")]
        public void Renderizar_PalavraLongaSemEspacoEmColunaEstreita_FicaDentroDaCelula(string cenario)
        {
            var (pdf, esquerdaMm, direitaMm) = CenarioPalavraLonga(cenario);
            const double tolerancia = 0.5;
            // O MigraDoc desloca a tabela para a esquerda pelo recuo interno da célula (3 pt), para o texto alinhar com a
            // margem: o texto começa em esquerdaMm e a borda direita da célula fica 3 pt antes de direitaMm.
            var esquerda = Pontos(esquerdaMm) - tolerancia;
            var direita = Pontos(direitaMm) - 3 + tolerancia;

            var letras = Letras(pdf).Where(l => l.Value == "W").ToList();

            letras.Should().HaveCount(60, "a palavra inteira tem de ser desenhada, e nenhum outro texto da capa tem W");
            var foraDaCelula = letras
                .Where(l => l.StartBaseLine.X < esquerda || l.EndBaseLine.X > direita)
                .Select(l => $"x={l.StartBaseLine.X:0.0}..{l.EndBaseLine.X:0.0} pt")
                .ToList();
            foraDaCelula.Should().BeEmpty(
                $"o texto da célula vai de {esquerda:0.0} a {direita:0.0} pt e não pode invadir a célula vizinha");
        }

        [Theory]
        [InlineData(" ")]
        [InlineData("\n")]
        public void GerarRddv_LocalDaViagemMaisAltoQueUmaPagina_NenhumTrechoSePerde(string separador)
        {
            // 500 marcadores: 3.500 caracteres em texto corrido ou 500 linhas, mais do que uma célula de grade comporta numa página.
            const int quantidade = 500;
            var rddv = FonteExportacaoFalsa.Rddv(45) with { LocalViagem = string.Join(separador, Enumerable.Repeat("LOCALX", quantidade)) };

            var pdf = CapaExportacao.GerarRddv(rddv, [], Rodape);

            Regex.Matches(TextoExtraido(pdf), "LOCALX").Count.Should().Be(quantidade,
                "uma linha de tabela do MigraDoc não quebra de página: o campo não pode ficar cortado no fim da página");
        }

        [Fact]
        public void Renderizar_TextoEmPolonesTurcoGregoECirilico_SaiIgualNoTextoDoPdf()
        {
            // O código do cabeçalho sai em negrito (Roboto 700) e o parágrafo em regular: as duas faces precisam dos glifos.
            const string texto = "Łódź Şişecam Ελληνικά Кириллица";
            var modelo = new ModeloCapa(CapaExportacao.TituloSolicitacao, texto, [new ParagrafoCapa(texto)]);

            var pdf = CapaExportacao.Renderizar(modelo, Rodape);

            Regex.Matches(TextoExtraido(pdf), Regex.Escape(texto.Replace(" ", ""))).Count.Should().Be(2,
                "as letras fora do subconjunto latino (Ł, ź, Ş, ş, grego, cirílico) não podem virar quadrados nem sumir");
        }

        [Fact]
        public void PdfSharp_VersaoDoPacote_EAUltimaComLicencaMit()
        {
            var pdfSharp = typeof(PdfSharp.Pdf.PdfDocument).Assembly.GetName();
            var migraDoc = typeof(Document).Assembly.GetName();

            const string motivo = "o PDFsharp/MigraDoc está fixo em 6.2.4, a última versão com licença MIT: a 6.5.0 passou a AGPL-3.0, " +
                "que obrigaria a publicar o código do sistema; não atualize sem rever a licença";
            pdfSharp.Version.Should().Be(new Version(6, 2, 4, 0), motivo);
            migraDoc.Version.Should().Be(new Version(6, 2, 4, 0), motivo);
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
