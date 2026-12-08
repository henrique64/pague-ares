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
