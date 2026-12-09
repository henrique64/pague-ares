using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ares.PagueAres.Application.Configuration;
using Ares.PagueAres.Application.Exportacao;
using Ares.PagueAres.Application.Exportacao.Capa;
using Ares.PagueAres.Domain.Dtos.Exportacao;
using Ares.PagueAres.Domain.Enums;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.Extensions.Options;
using PdfSharp.Pdf.IO;

namespace Ares.PagueAres.Tests.Unit.Exportacao
{
    public class GeradorPacoteTests
    {
        private static readonly string[] EntradasDaRaiz = ["LEIA-ME.txt", "titulos.xlsx", "indice.csv", "indice.json"];

        private static readonly Regex EntradaDeTitulo = new(@"^(SOL|RDDV)-\d{6,}/[^/]+$", RegexOptions.CultureInvariant);

        private sealed class ProgressoSincrono : IProgress<ProgressoExportacao>
        {
            public List<ProgressoExportacao> Relatos { get; } = [];
            public void Report(ProgressoExportacao value) => Relatos.Add(value);
        }

        /// <summary>Cancela o token ao relatar o progresso de um dado número de títulos (para cancelar entre uma capa e a seguinte).</summary>
        private sealed class ProgressoQueCancela(CancellationTokenSource cts, int aposTitulos) : IProgress<ProgressoExportacao>
        {
            public List<ProgressoExportacao> Relatos { get; } = [];

            public void Report(ProgressoExportacao value)
            {
                Relatos.Add(value);
                if (value.TitulosProcessados == aposTitulos)
                {
                    cts.Cancel();
                }
            }
        }

        private sealed class Pacote(byte[] bytes, ResultadoPacoteExportacao resultado) : IDisposable
        {
            public ZipArchive Zip { get; } = new(new MemoryStream(bytes), ZipArchiveMode.Read);
            public ResultadoPacoteExportacao Resultado { get; } = resultado;

            public byte[] Ler(string entrada)
            {
                using var fluxo = Zip.GetEntry(entrada)!.Open();
                using var copia = new MemoryStream();
                fluxo.CopyTo(copia);
                return copia.ToArray();
            }

            public XLWorkbook Planilha() => new(new MemoryStream(Ler("titulos.xlsx")));

            public void Dispose() => Zip.Dispose();
        }

        private static GeradorPacoteExportacao CriarGerador(IFonteExportacao fonte, ExportacaoSettings? settings = null) =>
            new(fonte, Options.Create(settings ?? new ExportacaoSettings()), FusoDeTeste.Criar());

        private static async Task<Pacote> GerarAsync(FonteExportacaoFalsa fonte, FiltroExportacaoDto? filtro = null,
            IProgress<ProgressoExportacao>? progresso = null, int idExportacao = 42)
        {
            using var destino = new MemoryStream();
            var resultado = await CriarGerador(fonte).GerarAsync(idExportacao, filtro ?? new FiltroExportacaoDto(), destino, progresso, CancellationToken.None);
            return new Pacote(destino.ToArray(), resultado);
        }

        private static byte[] Bytes(int tamanho, int semente)
        {
            var bytes = new byte[tamanho];
            new Random(semente).NextBytes(bytes);
            return bytes;
        }

        /// <summary>Duas solicitações (uma sem anexo), um RDDV com despesas e anexos com nomes hostis.</summary>
        private static FonteExportacaoFalsa FonteCompleta()
        {
            var fonte = new FonteExportacaoFalsa();
            fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(123));
            fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(124));
            fonte.Rddvs.Add(FonteExportacaoFalsa.Rddv(45));
            fonte.Despesas.Add(FonteExportacaoFalsa.Despesa(900, 45));
            fonte.Despesas.Add(FonteExportacaoFalsa.Despesa(901, 45));

            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 123, 1, "Nota Fiscal", "boleto março.pdf", Bytes(1000, 1));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 123, 2, "Nota Fiscal", "../../etc/passwd", Bytes(10, 2));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 123, 3, "Comprovante", "C:\\Windows\\x.exe", Bytes(20, 3));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 123, 4, "Comprovante", "a/b\\c;d.pdf", Bytes(30, 4));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 123, 5, "", "", Bytes(0, 5));
            fonte.AdicionarAnexoBase64(TipoTituloExportacao.Rddv, 45, 6, "Recibo", "recibo.jpg",
                "data:image/jpeg;base64," + Convert.ToBase64String(Bytes(5000, 6)));
            fonte.AdicionarAnexo(TipoTituloExportacao.Rddv, 45, 7, "Recibo", "RECIBO.JPG", Bytes(40, 7));
            return fonte;
        }

        [Fact]
        public async Task Gerar_EntradasFicamNaRaizOuDentroDeUmaPastaDeTitulo()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            var nomes = pacote.Zip.Entries.Select(e => e.FullName).ToList();

            nomes.Where(n => !n.Contains('/')).Should().BeEquivalentTo(EntradasDaRaiz);
            nomes.Where(n => !EntradasDaRaiz.Contains(n)).Should().NotBeEmpty()
                .And.AllSatisfy(n => EntradaDeTitulo.IsMatch(n).Should().BeTrue($"a entrada '{n}' deve ficar dentro da pasta do título"));
            nomes.Should().NotContain(n => n.Contains("..") || n.Contains('\\') || n.Contains(':'));
            nomes.Should().OnlyHaveUniqueItems(n => n.ToUpperInvariant());
        }

        [Fact]
        public async Task Gerar_NomesDosAnexosSeguemOContrato()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            // Com anexos incluídos, toda pasta de título começa pela capa em PDF, inclusive a do título sem anexo.
            pacote.Zip.Entries.Select(e => e.FullName).Where(n => n.Contains('/')).Should().BeEquivalentTo(
                "SOL-000123/00-CAPA-SOL-000123.pdf",
                "SOL-000123/Nota Fiscal - boleto março.pdf",
                "SOL-000123/Nota Fiscal - anexo-2.etcpasswd",
                "SOL-000123/Comprovante - CWindowsx.exe",
                "SOL-000123/Comprovante - abc;d.pdf",
                "SOL-000123/Documento - anexo-5",
                "SOL-000124/00-CAPA-SOL-000124.pdf",
                "RDDV-000045/00-CAPA-RDDV-000045.pdf",
                "RDDV-000045/Recibo - recibo.jpg",
                "RDDV-000045/Recibo - RECIBO (2).JPG");
        }

        [Fact]
        public async Task Gerar_EscreveAnexosAntesDosArquivosDaRaizNaOrdemDoContrato()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            var nomes = pacote.Zip.Entries.Select(e => e.FullName).ToList();

            nomes.TakeLast(4).Should().Equal("titulos.xlsx", "indice.csv", "indice.json", "LEIA-ME.txt");
        }

        [Fact]
        public async Task Gerar_TamanhoEShaDoIndiceBatemComOConteudo()
        {
            var fonte = FonteCompleta();
            using var pacote = await GerarAsync(fonte);

            using var json = JsonDocument.Parse(pacote.Ler("indice.json"));
            var arquivos = json.RootElement.GetProperty("arquivos").EnumerateArray().ToList();
            arquivos.Should().HaveCount(7);

            foreach (var arquivo in arquivos)
            {
                var caminho = arquivo.GetProperty("caminhoRelativo").GetString()!;
                var conteudo = pacote.Ler(caminho);

                arquivo.GetProperty("tamanhoBytes").GetInt64().Should().Be(conteudo.LongLength);
                arquivo.GetProperty("sha256").GetString().Should().Be(Convert.ToHexStringLower(SHA256.HashData(conteudo)));
            }

            var linhasCsv = LinhasCsv(pacote.Ler("indice.csv"));
            foreach (var linha in linhasCsv.Skip(1))
            {
                var campos = DividirCsv(linha);
                var conteudo = pacote.Ler(campos[5]);
                campos[6].Should().Be(conteudo.LongLength.ToString());
                campos[7].Should().Be(Convert.ToHexStringLower(SHA256.HashData(conteudo)));
            }

            pacote.Resultado.TotalAnexos.Should().Be(7);
            pacote.Resultado.BytesAnexos.Should().Be(1000 + 10 + 20 + 30 + 0 + 5000 + 40);
            pacote.Resultado.TotalTitulos.Should().Be(3);
        }

        [Fact]
        public async Task Gerar_ConteudoDecodificadoEhIgualAoOriginal_InclusiveComPrefixoData()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            pacote.Ler("SOL-000123/Nota Fiscal - boleto março.pdf").Should().Equal(Bytes(1000, 1));
            pacote.Ler("RDDV-000045/Recibo - recibo.jpg").Should().Equal(Bytes(5000, 6));
            pacote.Ler("SOL-000123/Documento - anexo-5").Should().BeEmpty();
        }

        [Fact]
        public async Task Gerar_Base64ComQuebrasDeLinhaSemPreenchimentoEEmVariosBlocos_DecodificaIgual()
        {
            var original = Bytes(3 * DecodificadorBase64.TamanhoBloco + 1234, 99);
            var base64 = Convert.ToBase64String(original, Base64FormattingOptions.InsertLineBreaks).TrimEnd('=');
            var fonte = new FonteExportacaoFalsa();
            fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(1));
            fonte.AdicionarAnexoBase64(TipoTituloExportacao.Solicitacao, 1, 1, "Nota Fiscal", "grande.bin", base64);

            using var pacote = await GerarAsync(fonte);

            pacote.Ler("SOL-000001/Nota Fiscal - grande.bin").Should().Equal(original);
        }

        [Theory]
        [InlineData("isto não é base64!")]
        [InlineData("QUJD$")]
        [InlineData("QUJDRA==QUJD")]
        [InlineData("data:application/pdf;base64")]
        [InlineData("Q")]
        public async Task Gerar_Base64Invalido_LancaExportacaoExceptionComMensagemAmigavel(string base64)
        {
            var fonte = new FonteExportacaoFalsa();
            fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(123));
            fonte.AdicionarAnexoBase64(TipoTituloExportacao.Solicitacao, 123, 1, "Nota Fiscal", "boleto.pdf", base64);

            var acao = async () => await GerarAsync(fonte);

            var excecao = (await acao.Should().ThrowExactlyAsync<ExportacaoException>()).Which;
            excecao.Message.Should().Be("O anexo boleto.pdf do título SOL-000123 está corrompido e não pôde ser exportado.");
            excecao.InnerException.Should().BeNull();
            excecao.Message.Should().NotContainAny("Base-64", "base-64", "FormatException", "System.");
        }

        [Fact]
        public async Task Gerar_Planilha_TemAsQuatroAbasNaOrdemComOsCabecalhosDoContrato()
        {
            using var pacote = await GerarAsync(FonteCompleta());
            using var planilha = pacote.Planilha();

            planilha.Worksheets.Select(w => w.Name).Should().Equal("Solicitações", "RDDVs", "Despesas dos RDDVs", "Anexos");

            Cabecalho(planilha.Worksheet("Solicitações")).Should().Equal(
                "Código", "Id", "Tipo de solicitação", "Tipo de pagamento", "Forma de pagamento", "Departamento", "Solicitante",
                "Atribuído a", "Gestor", "Data de inclusão", "Data do documento", "Data de vencimento", "Nº do documento",
                "Descrição", "Valor", "Parcelado", "Parcelas", "Centro de custo", "Projeto", "PCA", "Parceiro",
                "Documento do parceiro", "Código do parceiro", "Banco", "Agência", "Conta", "Observação", "Status gestor",
                "Data aprovação gestor", "Observação do gestor", "Status financeiro", "Data aprovação financeiro",
                "Observação do setor", "Status contábil", "Data aprovação contábil", "Qtde. de anexos");

            Cabecalho(planilha.Worksheet("RDDVs")).Should().Equal(
                "Código", "Id", "Tipo de relatório", "Funcionário", "CPF", "Departamento", "Solicitante", "Atribuído a", "Gestor",
                "Finalidade", "Tipo de viagem", "Local da viagem", "Data início", "Data fim", "Data de cadastro", "Data de vencimento",
                "Moeda", "Diária de viagem", "Diárias", "Valor da diária", "Valor do km", "Adiantamento", "Valor do adiantamento",
                "Saldo cartão VTM", "Valor líquido do RDDV", "Centro de custo", "Projeto", "PCA", "Banco", "Agência", "Conta",
                "Observação", "Status gestor", "Data aprovação gestor", "Observação do gestor", "Status financeiro",
                "Data aprovação financeiro", "Observação do setor", "Status contábil", "Data aprovação contábil", "Qtde. de anexos");

            Cabecalho(planilha.Worksheet("Despesas dos RDDVs")).Should().Equal(
                "Código do RDDV", "Id da despesa", "Data da despesa", "Tipo de despesa", "Moeda", "Quantidade", "Valor");

            Cabecalho(planilha.Worksheet("Anexos")).Should().Equal(
                "Código do título", "Tipo do título", "Tipo de documento", "Nome original", "Arquivo no pacote", "Tamanho (bytes)",
                "SHA-256", "Data de envio");

            foreach (var aba in planilha.Worksheets)
            {
                aba.Cell(1, 1).Style.Font.Bold.Should().BeTrue($"o cabeçalho da aba {aba.Name} é negrito");
                aba.SheetView.SplitRow.Should().Be(1, $"o cabeçalho da aba {aba.Name} fica congelado");
                aba.AutoFilter.IsEnabled.Should().BeTrue($"a aba {aba.Name} tem filtro automático");
            }
        }

        [Fact]
        public async Task Gerar_Planilha_CelulasTemOsTiposDoContrato()
        {
            using var pacote = await GerarAsync(FonteCompleta());
            using var planilha = pacote.Planilha();

            var sol = planilha.Worksheet("Solicitações");
            var linha123 = LinhaPorValor(sol, "SOL-000123");
            Celula(sol, linha123, "Id").DataType.Should().Be(XLDataType.Number);
            Celula(sol, linha123, "Id").GetValue<int>().Should().Be(123);
            Celula(sol, linha123, "Data de inclusão").DataType.Should().Be(XLDataType.DateTime);
            Celula(sol, linha123, "Data de inclusão").GetDateTime().Should().Be(new DateTime(2026, 11, 2));
            Celula(sol, linha123, "Data de inclusão").Style.NumberFormat.Format.Should().Be("dd/mm/yyyy");
            Celula(sol, linha123, "Data aprovação gestor").DataType.Should().Be(XLDataType.DateTime);
            Celula(sol, linha123, "Data aprovação gestor").GetDateTime().Should().Be(new DateTime(2026, 11, 2, 14, 5, 0));
            Celula(sol, linha123, "Data aprovação gestor").Style.NumberFormat.Format.Should().Be("dd/mm/yyyy hh:mm");
            Celula(sol, linha123, "Valor").DataType.Should().Be(XLDataType.Number);
            Celula(sol, linha123, "Valor").GetDouble().Should().Be(1234.56);
            Celula(sol, linha123, "Valor").Style.NumberFormat.Format.Should().Be("#,##0.00");
            Celula(sol, linha123, "Documento do parceiro").DataType.Should().Be(XLDataType.Text);
            Celula(sol, linha123, "Documento do parceiro").GetString().Should().Be("00.000.000/0000-00");
            Celula(sol, linha123, "Agência").DataType.Should().Be(XLDataType.Text);
            Celula(sol, linha123, "Agência").GetString().Should().Be("0001");
            Celula(sol, linha123, "Nº do documento").DataType.Should().Be(XLDataType.Text);
            Celula(sol, linha123, "Nº do documento").GetString().Should().Be("000123");
            Celula(sol, linha123, "Parcelado").GetString().Should().Be("Não");
            Celula(sol, linha123, "Parcelas").IsEmpty().Should().BeTrue("valor nulo sai como célula vazia");
            Celula(sol, linha123, "Data aprovação financeiro").IsEmpty().Should().BeTrue();
            Celula(sol, linha123, "Qtde. de anexos").DataType.Should().Be(XLDataType.Number);
            Celula(sol, linha123, "Qtde. de anexos").GetValue<int>().Should().Be(5);
            Celula(sol, LinhaPorValor(sol, "SOL-000124"), "Qtde. de anexos").GetValue<int>().Should().Be(0);

            var rddv = planilha.Worksheet("RDDVs");
            var linha45 = LinhaPorValor(rddv, "RDDV-000045");
            Celula(rddv, linha45, "CPF").DataType.Should().Be(XLDataType.Text);
            Celula(rddv, linha45, "CPF").GetString().Should().Be("000.000.000-00");
            Celula(rddv, linha45, "Data início").DataType.Should().Be(XLDataType.DateTime);
            Celula(rddv, linha45, "Data de cadastro").GetDateTime().Should().Be(new DateTime(2026, 10, 23));
            Celula(rddv, linha45, "Diárias").DataType.Should().Be(XLDataType.Number);
            Celula(rddv, linha45, "Valor líquido do RDDV").GetDouble().Should().Be(875.40);
            Celula(rddv, linha45, "Diária de viagem").GetString().Should().Be("Sim");
            Celula(rddv, linha45, "Adiantamento").IsEmpty().Should().BeTrue();
            Celula(rddv, linha45, "Data de vencimento").IsEmpty().Should().BeTrue();
            Celula(rddv, linha45, "Data aprovação contábil").DataType.Should().Be(XLDataType.DateTime);
            Celula(rddv, linha45, "Qtde. de anexos").GetValue<int>().Should().Be(2);

            var despesas = planilha.Worksheet("Despesas dos RDDVs");
            despesas.LastRowUsed()!.RowNumber().Should().Be(3);
            Celula(despesas, 2, "Código do RDDV").GetString().Should().Be("RDDV-000045");
            Celula(despesas, 2, "Id da despesa").DataType.Should().Be(XLDataType.Number);
            Celula(despesas, 2, "Data da despesa").DataType.Should().Be(XLDataType.DateTime);
            Celula(despesas, 2, "Valor").DataType.Should().Be(XLDataType.Number);
            Celula(despesas, 2, "Quantidade").DataType.Should().Be(XLDataType.Number);

            var anexos = planilha.Worksheet("Anexos");
            anexos.LastRowUsed()!.RowNumber().Should().Be(8);
            var linhaBoleto = LinhaPorValor(anexos, "SOL-000123/Nota Fiscal - boleto março.pdf", "Arquivo no pacote");
            Celula(anexos, linhaBoleto, "Tipo do título").GetString().Should().Be("Solicitação");
            Celula(anexos, linhaBoleto, "Tipo de documento").GetString().Should().Be("Nota Fiscal");
            Celula(anexos, linhaBoleto, "Nome original").GetString().Should().Be("boleto março.pdf");
            Celula(anexos, linhaBoleto, "Tamanho (bytes)").DataType.Should().Be(XLDataType.Number);
            Celula(anexos, linhaBoleto, "Tamanho (bytes)").GetValue<long>().Should().Be(1000);
            Celula(anexos, linhaBoleto, "SHA-256").GetString().Should().Be(Convert.ToHexStringLower(SHA256.HashData(Bytes(1000, 1))));
            Celula(anexos, linhaBoleto, "Data de envio").DataType.Should().Be(XLDataType.DateTime);
            Celula(anexos, linhaBoleto, "Data de envio").GetDateTime().Should().Be(new DateTime(2026, 11, 3, 10, 15, 0));
            var linhaSemTipo = LinhaPorValor(anexos, "SOL-000123/Documento - anexo-5", "Arquivo no pacote");
            Celula(anexos, linhaSemTipo, "Tipo de documento").GetString().Should().Be("Documento");
            Celula(anexos, LinhaPorValor(anexos, "RDDV-000045/Recibo - recibo.jpg", "Arquivo no pacote"), "Tipo do título")
                .GetString().Should().Be("RDDV");
        }

        [Fact]
        public async Task Gerar_Planilha_HiperlinksApontamParaEntradasExistentes()
        {
            using var pacote = await GerarAsync(FonteCompleta());
            using var planilha = pacote.Planilha();
            var entradas = pacote.Zip.Entries.Select(e => e.FullName).ToHashSet();

            var anexos = planilha.Worksheet("Anexos");
            var ultima = anexos.LastRowUsed()!.RowNumber();
            for (int linha = 2; linha <= ultima; linha++)
            {
                var celula = Celula(anexos, linha, "Arquivo no pacote");
                celula.HasHyperlink.Should().BeTrue();
                var hiperlink = celula.GetHyperlink();
                hiperlink.IsExternal.Should().BeTrue();
                hiperlink.ExternalAddress.IsAbsoluteUri.Should().BeFalse("o link é relativo à pasta extraída");
                var destino = Uri.UnescapeDataString(hiperlink.ExternalAddress.OriginalString);
                entradas.Should().Contain(destino);
                destino.Should().Be(celula.GetString());
            }

            var sol = planilha.Worksheet("Solicitações");
            var codigoComAnexos = Celula(sol, LinhaPorValor(sol, "SOL-000123"), "Código");
            codigoComAnexos.HasHyperlink.Should().BeTrue();
            var pasta = codigoComAnexos.GetHyperlink().ExternalAddress.OriginalString;
            pasta.Should().Be("SOL-000123/");
            entradas.Should().Contain(e => e.StartsWith(pasta, StringComparison.Ordinal));

            // Com anexos incluídos, todo título tem pasta (a capa vai nela), inclusive o que não tem anexo.
            var codigoSemAnexos = Celula(sol, LinhaPorValor(sol, "SOL-000124"), "Código");
            codigoSemAnexos.HasHyperlink.Should().BeTrue("o título sem anexo também ganha a pasta com a capa");
            var pastaSemAnexos = codigoSemAnexos.GetHyperlink().ExternalAddress.OriginalString;
            pastaSemAnexos.Should().Be("SOL-000124/");
            entradas.Should().Contain(e => e.StartsWith(pastaSemAnexos, StringComparison.Ordinal),
                "a pasta do hiperlink existe no ZIP (com a capa dentro)");

            var rddv = planilha.Worksheet("RDDVs");
            Celula(rddv, LinhaPorValor(rddv, "RDDV-000045"), "Código").GetHyperlink().ExternalAddress.OriginalString
                .Should().Be("RDDV-000045/");
        }

        [Fact]
        public async Task Gerar_Planilha_HiperlinkEscapaCerquilhaEPercentual()
        {
            var fonte = new FonteExportacaoFalsa();
            fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(1));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 1, 1, "Nota Fiscal", "boleto #3 100%.pdf", Bytes(5, 1));

            using var pacote = await GerarAsync(fonte);
            using var planilha = pacote.Planilha();

            var celula = Celula(planilha.Worksheet("Anexos"), 2, "Arquivo no pacote");
            celula.GetString().Should().Be("SOL-000001/Nota Fiscal - boleto #3 100%.pdf");
            celula.GetHyperlink().ExternalAddress.OriginalString.Should().Be("SOL-000001/Nota Fiscal - boleto %233 100%25.pdf");
            pacote.Zip.GetEntry(Uri.UnescapeDataString(celula.GetHyperlink().ExternalAddress.OriginalString)).Should().NotBeNull();
        }

        [Fact]
        public async Task Gerar_IndiceCsv_TemBomSeparadorCabecalhoEOrdem()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            var bytes = pacote.Ler("indice.csv");
            bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);

            var linhas = LinhasCsv(bytes);
            linhas[0].Should().Be("titulo;tipo_titulo;tipo_documento;nome_original;arquivo;caminho_relativo;tamanho_bytes;sha256");
            linhas.Should().HaveCount(8);

            var registros = linhas.Skip(1).Select(DividirCsv).ToList();
            registros.Should().AllSatisfy(r => r.Should().HaveCount(8));
            registros.Select(r => (r[0], r[4])).Should().BeInAscendingOrder(Comparer<(string, string)>.Create((a, b) =>
            {
                int porTitulo = string.CompareOrdinal(a.Item1, b.Item1);
                return porTitulo != 0 ? porTitulo : string.CompareOrdinal(a.Item2, b.Item2);
            }));

            var recibo = registros.Single(r => r[4] == "Recibo - recibo.jpg");
            recibo.Should().Equal("RDDV-000045", "RDDV", "Recibo", "recibo.jpg", "Recibo - recibo.jpg", "RDDV-000045/Recibo - recibo.jpg",
                "5000", Convert.ToHexStringLower(SHA256.HashData(Bytes(5000, 6))));

            // Campo com ";" sai entre aspas.
            linhas.Should().Contain(l => l.Contains("\"a/b\\c;d.pdf\"") && l.Contains("\"Comprovante - abc;d.pdf\"") && l.Contains("\"SOL-000123/Comprovante - abc;d.pdf\""));
            registros.Single(r => r[3] == "a/b\\c;d.pdf")[1].Should().Be("Solicitação");
        }

        [Fact]
        public void CampoCsv_EscapaSeparadorAspasEQuebraDeLinha()
        {
            IndiceExportacao.CampoCsv("simples").Should().Be("simples");
            IndiceExportacao.CampoCsv("a;b").Should().Be("\"a;b\"");
            IndiceExportacao.CampoCsv("diz \"oi\"").Should().Be("\"diz \"\"oi\"\"\"");
            IndiceExportacao.CampoCsv("linha\nnova").Should().Be("\"linha\nnova\"");
            IndiceExportacao.CampoCsv(null).Should().BeEmpty();
        }

        [Theory]
        [InlineData("=1+1", "'=1+1")]
        [InlineData("+55 11", "'+55 11")]
        [InlineData("-2", "'-2")]
        [InlineData("@SOMA(A1)", "'@SOMA(A1)")]
        [InlineData("\tcom tab", "'\tcom tab")]
        [InlineData("normal", "normal")]
        [InlineData("meio=igual", "meio=igual")]
        public void CampoCsv_ProtegeContraInjecaoDeFormula(string valor, string esperado)
        {
            IndiceExportacao.CampoCsv(valor).Should().Be(esperado);
        }

        [Fact]
        public void CampoCsv_ValorComCrNoInicioRecebePrefixoEFicaEntreAspas()
        {
            IndiceExportacao.CampoCsv("\rabc").Should().Be("\"'\rabc\"");
        }

        [Fact]
        public void CampoCsv_PrefixoVemAntesDasAspasQuandoOValorTemSeparador()
        {
            IndiceExportacao.CampoCsv("=a;b").Should().Be("\"'=a;b\"");
        }

        [Fact]
        public async Task Gerar_IndiceCsv_ProtegeNomeETipoQueComecamComCaractereDeFormula_EOJsonFicaIntacto()
        {
            var fonte = new FonteExportacaoFalsa();
            fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(1));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 1, 1, "=Tipo", "=HYPERLINK(\"http://exemplo.invalid\").pdf", Bytes(5, 1));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 1, 2, "Nota Fiscal", "+1.pdf", Bytes(6, 2));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 1, 3, "Nota Fiscal", "-2.pdf", Bytes(7, 3));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 1, 4, "Nota Fiscal", "@a.pdf", Bytes(8, 4));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 1, 5, "Nota Fiscal", "\tcom tab.pdf", Bytes(9, 5));
            fonte.AdicionarAnexo(TipoTituloExportacao.Solicitacao, 1, 6, "Nota Fiscal", "normal.pdf", Bytes(10, 6));

            using var pacote = await GerarAsync(fonte);

            var registros = LinhasCsv(pacote.Ler("indice.csv")).Skip(1).Select(DividirCsv).ToList();
            registros.Should().HaveCount(6);

            registros.Select(r => r[3]).Should().BeEquivalentTo(
                "'=HYPERLINK(\"http://exemplo.invalid\").pdf", "'+1.pdf", "'-2.pdf", "'@a.pdf", "'\tcom tab.pdf", "normal.pdf");
            registros.Single(r => r[3] == "normal.pdf")[2].Should().Be("Nota Fiscal");
            registros.Single(r => r[3].EndsWith("HYPERLINK(\"http://exemplo.invalid\").pdf"))[2].Should().Be("'=Tipo");
            registros.SelectMany(r => r).Should().OnlyContain(c => c.Length == 0 || !"=+-@\t\r".Contains(c[0]),
                "nenhuma célula do CSV pode começar com caractere que o Excel interpreta como fórmula");

            using var json = JsonDocument.Parse(pacote.Ler("indice.json"));
            json.RootElement.GetProperty("arquivos").EnumerateArray().Select(a => a.GetProperty("nomeOriginal").GetString())
                .Should().BeEquivalentTo("=HYPERLINK(\"http://exemplo.invalid\").pdf", "+1.pdf", "-2.pdf", "@a.pdf", "\tcom tab.pdf", "normal.pdf");
        }

        [Fact]
        public async Task Gerar_LeiaMe_MostraRotulosNosFiltrosDeStatusETipos()
        {
            var filtro = new FiltroExportacaoDto
            {
                StatusGestor = 2,
                StatusFinanceiro = 3,
                StatusContabil = 2,
                TipoSolicitacao = 2,
                TipoPagamento = 1,
                FormaPagamento = 2,
                TipoRelatorio = 3
            };

            using var pacote = await GerarAsync(FonteCompleta(), filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("Status gestor: Autorizado");
            texto.Should().Contain("Status financeiro: Negado");
            texto.Should().Contain("Status contábil: Lançado");
            texto.Should().Contain("Tipo de solicitação (só Solicitação): Pagamento");
            texto.Should().Contain("Tipo de pagamento (só Solicitação): Nacional");
            texto.Should().Contain("Forma de pagamento (só Solicitação): Transferência Bancária");
            texto.Should().Contain("Tipo de relatório (só RDDV): Reembolso");
            texto.Should().NotContain("(código)");
        }

        [Fact]
        public async Task Gerar_LeiaMe_CodigoSemRotuloConhecidoSaiComoCodigoN()
        {
            var filtro = new FiltroExportacaoDto { StatusGestor = 9, TipoPagamento = 7 };

            using var pacote = await GerarAsync(FonteCompleta(), filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("Status gestor: Código 9");
            texto.Should().Contain("Tipo de pagamento (só Solicitação): Código 7");
        }

        [Fact]
        public async Task Gerar_LeiaMe_HoraDeBrasiliaParaUmInstanteUtcFixo()
        {
            // 2026-11-26 15:30 UTC: o servidor pode estar em UTC (contêiner) ou na hora do Windows, mas o LEIA-ME diz Brasília.
            using var pacote = await GerarAsync(FonteCompleta());

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("Exportação nº 42, gerada em 26/11/2026 12:30 (horário de Brasília, UTC-03:00).");
            texto.Should().NotContain("horário do servidor");
        }

        [Fact]
        public async Task Gerar_LeiaMe_FusoConfiguradoDiferenteDeBrasiliaDizOIdEODeslocamento()
        {
            using var destino = new MemoryStream();
            var gerador = new GeradorPacoteExportacao(FonteCompleta(), Options.Create(new ExportacaoSettings()), FusoDeTeste.Criar("UTC"));
            var resultado = await gerador.GerarAsync(7, new FiltroExportacaoDto(), destino, null, CancellationToken.None);
            using var pacote = new Pacote(destino.ToArray(), resultado);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("Exportação nº 7, gerada em 26/11/2026 15:30 (fuso UTC, UTC+00:00).");
        }

        [Fact]
        public async Task Gerar_IndiceJson_TemOFormatoDoContrato()
        {
            var filtro = new FiltroExportacaoDto
            {
                DataSolicitacaoInicio = new DateTime(2026, 11, 1),
                NomeParceiro = "Fictício",
                StatusFinanceiro = 2
            };
            using var pacote = await GerarAsync(FonteCompleta(), filtro, idExportacao: 42);

            var bytes = pacote.Ler("indice.json");
            bytes.Take(3).Should().NotEqual(new byte[] { 0xEF, 0xBB, 0xBF }, "o JSON é UTF-8 sem BOM");
            Encoding.UTF8.GetString(bytes).Should().Contain("\n  \"versao\": 3", "o JSON é indentado");

            using var json = JsonDocument.Parse(bytes);
            var raiz = json.RootElement;
            raiz.EnumerateObject().Select(p => p.Name).Should().Equal("versao", "exportacaoId", "geradoEm", "filtros", "totais", "titulos", "arquivos");
            raiz.GetProperty("versao").GetInt32().Should().Be(3,
                "a versão 3 do contrato acrescenta a capa (titulos[].capa) à versão 2, que tem o tipo \"Solicitação\"/\"RDDV\" e o geradoEm com deslocamento");
            raiz.GetProperty("exportacaoId").GetInt32().Should().Be(42);
            var geradoEm = raiz.GetProperty("geradoEm").GetString()!;
            geradoEm.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}([+-]\d{2}:\d{2}|Z)$");
            DateTimeOffset.Parse(geradoEm).Should().Be(FusoDeTeste.InstanteFixo, "o relógio do teste é fixo; o instante é o mesmo, escrito com o deslocamento de Brasília");
            geradoEm.Should().EndWith("-03:00");

            var filtros = raiz.GetProperty("filtros");
            filtros.GetProperty("tipoTitulo").GetInt32().Should().Be(0);
            filtros.GetProperty("nomeParceiro").GetString().Should().Be("Fictício");
            filtros.GetProperty("statusFinanceiro").GetInt32().Should().Be(2);
            filtros.GetProperty("incluirAnexos").GetBoolean().Should().BeTrue();
            filtros.GetProperty("dataSolicitacaoInicio").GetDateTime().Should().Be(new DateTime(2026, 11, 1));

            var totais = raiz.GetProperty("totais");
            totais.GetProperty("solicitacoes").GetInt32().Should().Be(2);
            totais.GetProperty("rddvs").GetInt32().Should().Be(1);
            totais.GetProperty("despesas").GetInt32().Should().Be(2);
            totais.GetProperty("anexos").GetInt32().Should().Be(7);
            totais.GetProperty("bytesAnexos").GetInt64().Should().Be(6100);

            var titulos = raiz.GetProperty("titulos").EnumerateArray().ToList();
            titulos.Select(t => t.GetProperty("codigo").GetString()).Should().BeEquivalentTo("SOL-000123", "SOL-000124", "RDDV-000045");
            var sol123 = titulos.Single(t => t.GetProperty("codigo").GetString() == "SOL-000123");
            sol123.GetProperty("tipo").GetString().Should().Be("Solicitação");
            sol123.GetProperty("id").GetInt32().Should().Be(123);
            sol123.GetProperty("pasta").GetString().Should().Be("SOL-000123/");
            sol123.GetProperty("quantidadeAnexos").GetInt32().Should().Be(5);
            sol123.EnumerateObject().Select(p => p.Name).Should().Equal("codigo", "tipo", "id", "pasta", "quantidadeAnexos", "capa");
            var sol124 = titulos.Single(t => t.GetProperty("codigo").GetString() == "SOL-000124");
            sol124.GetProperty("pasta").GetString().Should().Be("SOL-000124/", "o título sem anexo tem pasta, com a capa dentro");
            sol124.GetProperty("quantidadeAnexos").GetInt32().Should().Be(0);
            titulos.Single(t => t.GetProperty("codigo").GetString() == "RDDV-000045").GetProperty("tipo").GetString().Should().Be("RDDV");

            // Formato exato da capa: o mesmo registro (arquivo, caminho, tamanho, SHA-256) dos anexos, mas fora de "arquivos".
            var capa = sol124.GetProperty("capa");
            capa.EnumerateObject().Select(p => p.Name).Should().Equal("arquivo", "caminhoRelativo", "tamanhoBytes", "sha256");
            capa.GetProperty("arquivo").GetString().Should().Be("00-CAPA-SOL-000124.pdf");
            capa.GetProperty("caminhoRelativo").GetString().Should().Be("SOL-000124/00-CAPA-SOL-000124.pdf");
            var bytesCapa = pacote.Ler("SOL-000124/00-CAPA-SOL-000124.pdf");
            capa.GetProperty("tamanhoBytes").GetInt64().Should().Be(bytesCapa.LongLength).And.BeGreaterThan(0);
            capa.GetProperty("sha256").GetString().Should().MatchRegex("^[0-9a-f]{64}$").And.Be(Convert.ToHexStringLower(SHA256.HashData(bytesCapa)));
            titulos.Should().AllSatisfy(t => t.GetProperty("capa").ValueKind.Should().Be(JsonValueKind.Object,
                "com anexos incluídos todo título tem capa"));

            var arquivos = raiz.GetProperty("arquivos").EnumerateArray().ToList();
            arquivos.Should().HaveCount(7);
            var boleto = arquivos.Single(a => a.GetProperty("arquivo").GetString() == "Nota Fiscal - boleto março.pdf");
            boleto.EnumerateObject().Select(p => p.Name).Should().Equal(
                "titulo", "tipoTitulo", "tipoDocumento", "nomeOriginal", "arquivo", "caminhoRelativo", "tamanhoBytes", "sha256");
            boleto.GetProperty("titulo").GetString().Should().Be("SOL-000123");
            boleto.GetProperty("tipoTitulo").GetString().Should().Be("Solicitação");
            boleto.GetProperty("tipoDocumento").GetString().Should().Be("Nota Fiscal");
            boleto.GetProperty("nomeOriginal").GetString().Should().Be("boleto março.pdf");
            boleto.GetProperty("caminhoRelativo").GetString().Should().Be("SOL-000123/Nota Fiscal - boleto março.pdf");
            boleto.GetProperty("tamanhoBytes").GetInt64().Should().Be(1000);

            // Mesma ordem do CSV.
            var caminhosCsv = LinhasCsv(pacote.Ler("indice.csv")).Skip(1).Select(l => DividirCsv(l)[5]);
            arquivos.Select(a => a.GetProperty("caminhoRelativo").GetString()).Should().Equal(caminhosCsv);
        }

        [Fact]
        public async Task Gerar_SemAnexos_NaoCriaPastasEDeixaAnexosVazios()
        {
            var fonte = FonteCompleta();

            using var pacote = await GerarAsync(fonte, new FiltroExportacaoDto { IncluirAnexos = false });

            pacote.Zip.Entries.Select(e => e.FullName).Should().BeEquivalentTo(EntradasDaRaiz);
            fonte.ChamadasListarAnexos.Should().Be(0);
            fonte.LeiturasDeConteudo.Should().Be(0);

            using var planilha = pacote.Planilha();
            planilha.Worksheet("Anexos").LastRowUsed()!.RowNumber().Should().Be(1);
            planilha.Worksheet("Solicitações").LastRowUsed()!.RowNumber().Should().Be(3);
            var sol = planilha.Worksheet("Solicitações");
            Celula(sol, LinhaPorValor(sol, "SOL-000123"), "Código").HasHyperlink.Should().BeFalse();

            using var json = JsonDocument.Parse(pacote.Ler("indice.json"));
            json.RootElement.GetProperty("arquivos").GetArrayLength().Should().Be(0);
            json.RootElement.GetProperty("titulos").EnumerateArray()
                .Should().AllSatisfy(t => t.GetProperty("pasta").ValueKind.Should().Be(JsonValueKind.Null));
            json.RootElement.GetProperty("titulos").EnumerateArray().Should().HaveCount(3)
                .And.AllSatisfy(t => t.GetProperty("capa").ValueKind.Should().Be(JsonValueKind.Null, "sem anexos incluídos não há capa"));
            LinhasCsv(pacote.Ler("indice.csv")).Should().HaveCount(1);
            pacote.Resultado.TotalAnexos.Should().Be(0);
            pacote.Resultado.BytesAnexos.Should().Be(0);
        }

        [Fact]
        public async Task Gerar_Capa_EhAPrimeiraEntradaDaPastaEOSeuNomeEMenorQueODeQualquerAnexo()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            var entradas = pacote.Zip.Entries.Select(e => e.FullName).ToList();
            var pastas = entradas.Where(n => n.Contains('/')).Select(n => n[..(n.IndexOf('/') + 1)]).Distinct().ToList();
            pastas.Should().BeEquivalentTo("SOL-000123/", "SOL-000124/", "RDDV-000045/");

            foreach (var pasta in pastas)
            {
                var daPasta = entradas.Where(n => n.StartsWith(pasta, StringComparison.Ordinal)).ToList();
                var codigo = pasta.TrimEnd('/');
                var capa = $"{pasta}00-CAPA-{codigo}.pdf";

                daPasta[0].Should().Be(capa, "a capa é escrita antes dos anexos do título");
                foreach (var anexo in daPasta.Skip(1))
                {
                    string.CompareOrdinal(anexo, capa).Should().BePositive(
                        $"o anexo '{anexo}' vem depois da capa na ordem ordinal e no Explorer");
                }
            }

            entradas.Where(n => n.StartsWith("SOL-000124/", StringComparison.Ordinal)).Should().HaveCount(1, "o título sem anexo só tem a capa");

            // Capas e anexos vêm antes dos arquivos da raiz, como antes.
            entradas.TakeLast(4).Should().Equal("titulos.xlsx", "indice.csv", "indice.json", "LEIA-ME.txt");
        }

        [Fact]
        public async Task Gerar_TituloSemAnexo_GanhaPastaSoComACapa()
        {
            var fonte = new FonteExportacaoFalsa();
            fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(7));
            fonte.Rddvs.Add(FonteExportacaoFalsa.Rddv(8));

            using var pacote = await GerarAsync(fonte);

            pacote.Zip.Entries.Select(e => e.FullName).Where(n => n.Contains('/')).Should().Equal(
                "RDDV-000008/00-CAPA-RDDV-000008.pdf", "SOL-000007/00-CAPA-SOL-000007.pdf");
            pacote.Resultado.TotalTitulos.Should().Be(2);
            pacote.Resultado.TotalAnexos.Should().Be(0);
            pacote.Resultado.BytesAnexos.Should().Be(0);

            using var json = JsonDocument.Parse(pacote.Ler("indice.json"));
            json.RootElement.GetProperty("titulos").EnumerateArray().Should().AllSatisfy(t =>
            {
                t.GetProperty("pasta").GetString().Should().Be(t.GetProperty("codigo").GetString() + "/");
                t.GetProperty("quantidadeAnexos").GetInt32().Should().Be(0);
                t.GetProperty("capa").ValueKind.Should().Be(JsonValueKind.Object);
            });
        }

        [Fact]
        public async Task Gerar_Capa_TamanhoEShaDoIndiceBatemComAEntradaEElaAbreComoPdf()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            using var json = JsonDocument.Parse(pacote.Ler("indice.json"));
            var titulos = json.RootElement.GetProperty("titulos").EnumerateArray().ToList();
            titulos.Should().HaveCount(3);

            foreach (var titulo in titulos)
            {
                var codigo = titulo.GetProperty("codigo").GetString()!;
                var capa = titulo.GetProperty("capa");
                capa.GetProperty("arquivo").GetString().Should().Be($"00-CAPA-{codigo}.pdf");
                var caminho = capa.GetProperty("caminhoRelativo").GetString()!;
                caminho.Should().Be($"{codigo}/00-CAPA-{codigo}.pdf");

                var conteudo = pacote.Ler(caminho);
                capa.GetProperty("tamanhoBytes").GetInt64().Should().Be(conteudo.LongLength);
                capa.GetProperty("sha256").GetString().Should().Be(Convert.ToHexStringLower(SHA256.HashData(conteudo)));

                Encoding.Latin1.GetString(conteudo, 0, 5).Should().Be("%PDF-");
                using var pdf = PdfReader.Open(new MemoryStream(conteudo), PdfDocumentOpenMode.Import);
                pdf.PageCount.Should().BeGreaterThan(0);
                pdf.Info.Title.Should().Be(codigo.StartsWith("SOL-", StringComparison.Ordinal) ? CapaExportacao.TituloSolicitacao : CapaExportacao.TituloRddv);
            }
        }

        /// <summary>
        /// Prova que o gerador entrega à capa os anexos listados (os metadados do planejamento), as despesas do RDDV e o rodapé
        /// da exportação (número, hora de geração no fuso e rótulo do fuso): o conteúdo das páginas da capa do pacote é o mesmo
        /// de uma capa gerada à parte com esses dados. As páginas são comparadas pelo conteúdo decodificado, não pelos bytes
        /// do arquivo, porque o PDF leva um identificador aleatório.
        /// </summary>
        [Fact]
        public async Task Gerar_Capa_UsaOsAnexosListadosAsDespesasEORodapeDaExportacao()
        {
            var fonte = FonteCompleta();
            using var pacote = await GerarAsync(fonte, idExportacao: 42);

            var rodape = new RodapeCapa(42, new DateTimeOffset(2026, 11, 26, 12, 30, 0, TimeSpan.FromHours(-3)), "horário de Brasília, UTC-03:00");
            var anexosSol123 = fonte.Anexos.Where(a => a.TipoTitulo == TipoTituloExportacao.Solicitacao && a.IdTitulo == 123).ToList();

            var esperadaSol123 = CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), anexosSol123, rodape);
            var esperadaSol124 = CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(124), [], rodape);
            var esperadaRddv45 = CapaExportacao.GerarRddv(FonteExportacaoFalsa.Rddv(45), fonte.Despesas, rodape);

            ConteudoDasPaginas(pacote.Ler("SOL-000123/00-CAPA-SOL-000123.pdf")).Should().Equal(ConteudoDasPaginas(esperadaSol123));
            ConteudoDasPaginas(pacote.Ler("SOL-000124/00-CAPA-SOL-000124.pdf")).Should().Equal(ConteudoDasPaginas(esperadaSol124));
            ConteudoDasPaginas(pacote.Ler("RDDV-000045/00-CAPA-RDDV-000045.pdf")).Should().Equal(ConteudoDasPaginas(esperadaRddv45));

            // O teste tem poder de prova: a capa feita sem os anexos, com outro rodapé ou sem as despesas tem outro conteúdo.
            var semAnexos = CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), [], rodape);
            var outroRodape = CapaExportacao.GerarSolicitacao(FonteExportacaoFalsa.Solicitacao(123), anexosSol123, rodape with { IdExportacao = 43 });
            var semDespesas = CapaExportacao.GerarRddv(FonteExportacaoFalsa.Rddv(45), [], rodape);
            ConteudoDasPaginas(semAnexos).Should().NotEqual(ConteudoDasPaginas(esperadaSol123));
            ConteudoDasPaginas(outroRodape).Should().NotEqual(ConteudoDasPaginas(esperadaSol123));
            ConteudoDasPaginas(semDespesas).Should().NotEqual(ConteudoDasPaginas(esperadaRddv45));
        }

        [Fact]
        public async Task Gerar_Capa_NaoContaComoAnexoNosTotaisNoCsvNemNaAbaAnexos()
        {
            using var pacote = await GerarAsync(FonteCompleta());

            pacote.Resultado.TotalTitulos.Should().Be(3);
            pacote.Resultado.TotalAnexos.Should().Be(7);
            pacote.Resultado.BytesAnexos.Should().Be(6100);

            using var json = JsonDocument.Parse(pacote.Ler("indice.json"));
            var totais = json.RootElement.GetProperty("totais");
            totais.GetProperty("anexos").GetInt32().Should().Be(7);
            totais.GetProperty("bytesAnexos").GetInt64().Should().Be(6100);
            var arquivos = json.RootElement.GetProperty("arquivos").EnumerateArray().ToList();
            arquivos.Should().HaveCount(7);
            arquivos.Select(a => a.GetProperty("arquivo").GetString()).Should().NotContain(a => a!.StartsWith("00-CAPA-", StringComparison.Ordinal));
            json.RootElement.GetProperty("titulos").EnumerateArray().Select(t => t.GetProperty("quantidadeAnexos").GetInt32())
                .Should().BeEquivalentTo([5, 0, 2], "a quantidade de anexos de cada título não conta a capa");

            var linhasCsv = LinhasCsv(pacote.Ler("indice.csv"));
            linhasCsv.Should().HaveCount(8);
            linhasCsv.Should().NotContain(l => l.Contains("00-CAPA-", StringComparison.Ordinal));

            using var planilha = pacote.Planilha();
            var anexos = planilha.Worksheet("Anexos");
            anexos.LastRowUsed()!.RowNumber().Should().Be(8);
            for (int linha = 2; linha <= 8; linha++)
            {
                Celula(anexos, linha, "Arquivo no pacote").GetString().Should().NotContain("00-CAPA-");
            }

            var sol = planilha.Worksheet("Solicitações");
            Celula(sol, LinhaPorValor(sol, "SOL-000123"), "Qtde. de anexos").GetValue<int>().Should().Be(5);
            Celula(sol, LinhaPorValor(sol, "SOL-000124"), "Qtde. de anexos").GetValue<int>().Should().Be(0);
            var rddv = planilha.Worksheet("RDDVs");
            Celula(rddv, LinhaPorValor(rddv, "RDDV-000045"), "Qtde. de anexos").GetValue<int>().Should().Be(2);
        }

        [Fact]
        public async Task Gerar_LimiteDeBytesIgualAosBytesDosAnexos_NaoEstouraPorCausaDasCapas()
        {
            // Os anexos de FonteCompleta somam 6100 bytes; as três capas juntas passam de 6100 (dezenas de KB cada uma).
            using var destino = new MemoryStream();
            var gerador = CriarGerador(FonteCompleta(), new ExportacaoSettings { MaxBytesPorExportacao = 6100 });

            var resultado = await gerador.GerarAsync(1, new FiltroExportacaoDto(), destino, null, CancellationToken.None);

            resultado.BytesAnexos.Should().Be(6100);
            using var pacote = new Pacote(destino.ToArray(), resultado);
            pacote.Zip.Entries.Where(e => e.Name.StartsWith("00-CAPA-", StringComparison.Ordinal)).Sum(e => e.Length)
                .Should().BeGreaterThan(6100, "o limite é só dos anexos: as capas não entram na soma");

            var acao = async () => await CriarGerador(FonteCompleta(), new ExportacaoSettings { MaxBytesPorExportacao = 6099 })
                .GerarAsync(1, new FiltroExportacaoDto(), new MemoryStream(), null, CancellationToken.None);
            await acao.Should().ThrowExactlyAsync<ExportacaoException>();
        }

        [Fact]
        public async Task Gerar_CancelamentoNaGeracaoDasCapas_Interrompe()
        {
            // Sem anexos não há leitura de conteúdo para cancelar: a única checagem possível é a de cada capa.
            var fonte = new FonteExportacaoFalsa();
            for (int id = 1; id <= 5; id++)
            {
                fonte.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(id));
            }

            using var cts = new CancellationTokenSource();
            var progresso = new ProgressoQueCancela(cts, aposTitulos: 2);

            var acao = async () => await CriarGerador(fonte).GerarAsync(1, new FiltroExportacaoDto(), new MemoryStream(), progresso, cts.Token);

            await acao.Should().ThrowAsync<OperationCanceledException>();
            progresso.Relatos.Should().Equal(new ProgressoExportacao(0, 5), new ProgressoExportacao(1, 5), new ProgressoExportacao(2, 5));
        }

        [Fact]
        public async Task Gerar_Capas_NaoLeemConteudoDeAnexo()
        {
            var comAnexos = FonteCompleta();
            using (await GerarAsync(comAnexos))
            {
                comAnexos.LeiturasDeConteudo.Should().Be(comAnexos.Anexos.Count, "só os anexos são lidos; a capa usa metadados");
                comAnexos.MaximoLeiturasSimultaneas.Should().Be(1);
            }

            var semAnexos = new FonteExportacaoFalsa();
            semAnexos.Solicitacoes.Add(FonteExportacaoFalsa.Solicitacao(1));
            semAnexos.Rddvs.Add(FonteExportacaoFalsa.Rddv(2));
            using (await GerarAsync(semAnexos))
            {
                semAnexos.LeiturasDeConteudo.Should().Be(0);
            }
        }

        [Fact]
        public async Task Gerar_TipoTituloRddv_GeraCapaSoDosRddvs()
        {
            using var pacote = await GerarAsync(FonteCompleta(), new FiltroExportacaoDto { TipoTitulo = TipoTituloExportacao.Rddv });

            pacote.Zip.Entries.Select(e => e.FullName).Where(n => n.Contains('/')).Should().Equal(
                "RDDV-000045/00-CAPA-RDDV-000045.pdf", "RDDV-000045/Recibo - RECIBO (2).JPG", "RDDV-000045/Recibo - recibo.jpg");
        }

        [Fact]
        public async Task Gerar_TipoTituloSolicitacao_NaoListaRddvs()
        {
            using var pacote = await GerarAsync(FonteCompleta(), new FiltroExportacaoDto { TipoTitulo = TipoTituloExportacao.Solicitacao });

            pacote.Zip.Entries.Should().NotContain(e => e.FullName.StartsWith("RDDV-", StringComparison.Ordinal));
            using var planilha = pacote.Planilha();
            planilha.Worksheet("RDDVs").LastRowUsed()!.RowNumber().Should().Be(1);
            planilha.Worksheet("Despesas dos RDDVs").LastRowUsed()!.RowNumber().Should().Be(1);
            pacote.Resultado.TotalTitulos.Should().Be(2);
        }

        [Fact]
        public async Task Gerar_LeAnexosUmDeCadaVez()
        {
            var fonte = FonteCompleta();

            using var pacote = await GerarAsync(fonte);

            fonte.LeiturasDeConteudo.Should().Be(7);
            fonte.MaximoLeiturasSimultaneas.Should().Be(1);
        }

        [Fact]
        public async Task Gerar_AnexoRemovidoDepoisDaListagem_FicaForaDoPacote()
        {
            var fonte = FonteCompleta();
            fonte.Conteudos[2] = null;

            using var pacote = await GerarAsync(fonte);

            pacote.Zip.GetEntry("SOL-000123/Nota Fiscal - anexo-2.etcpasswd").Should().BeNull();
            pacote.Resultado.TotalAnexos.Should().Be(6);
            using var json = JsonDocument.Parse(pacote.Ler("indice.json"));
            json.RootElement.GetProperty("arquivos").GetArrayLength().Should().Be(6);
            LinhasCsv(pacote.Ler("indice.csv")).Should().HaveCount(7);
        }

        [Fact]
        public async Task Gerar_ReportaProgressoAposCadaTitulo()
        {
            var progresso = new ProgressoSincrono();

            using var pacote = await GerarAsync(FonteCompleta(), progresso: progresso);

            progresso.Relatos.Should().Equal(
                new ProgressoExportacao(0, 3), new ProgressoExportacao(1, 3), new ProgressoExportacao(2, 3), new ProgressoExportacao(3, 3));
        }

        [Fact]
        public async Task Gerar_SomaDeBytesAcimaDoLimite_LancaExportacaoException()
        {
            var fonte = FonteCompleta();
            var gerador = CriarGerador(fonte, new ExportacaoSettings { MaxBytesPorExportacao = 3000 });

            var acao = async () => await gerador.GerarAsync(1, new FiltroExportacaoDto(), new MemoryStream(), null, CancellationToken.None);

            var excecao = (await acao.Should().ThrowExactlyAsync<ExportacaoException>()).Which;
            excecao.Message.Should().Contain("limite").And.Contain("filtros menores");
            excecao.InnerException.Should().BeNull();
        }

        [Fact]
        public async Task Gerar_CancelamentoEntreAnexos_Interrompe()
        {
            var fonte = FonteCompleta();
            using var cts = new CancellationTokenSource();
            fonte.AposLeitura = _ => cts.Cancel();

            var acao = async () => await CriarGerador(fonte).GerarAsync(1, new FiltroExportacaoDto(), new MemoryStream(), null, cts.Token);

            await acao.Should().ThrowAsync<OperationCanceledException>();
            fonte.LeiturasDeConteudo.Should().Be(1);
        }

        [Fact]
        public async Task Gerar_LeiaMe_PeriodoDaSolicitacaoUsaORotuloDoFormulario()
        {
            var filtro = new FiltroExportacaoDto
            {
                DataSolicitacaoInicio = new DateTime(2025, 11, 9),
                DataSolicitacaoFim = new DateTime(2025, 11, 13)
            };

            using var pacote = await GerarAsync(FonteCompleta(), filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("- Período da solicitação (RDDV: cadastro): de 09/11/2025 a 13/11/2025\r\n");
            texto.Should().NotContain("Data da solicitação");
        }

        [Fact]
        public async Task Gerar_LeiaMe_PeriodoDaSolicitacaoSoComInicioOuSoComFim()
        {
            using var soInicio = await GerarAsync(FonteCompleta(), new FiltroExportacaoDto { DataSolicitacaoInicio = new DateTime(2025, 11, 9) });
            using var soFim = await GerarAsync(FonteCompleta(), new FiltroExportacaoDto { DataSolicitacaoFim = new DateTime(2025, 11, 13) });

            Encoding.UTF8.GetString(soInicio.Ler("LEIA-ME.txt")).Should().Contain("Período da solicitação (RDDV: cadastro): a partir de 09/11/2025");
            Encoding.UTF8.GetString(soFim.Ler("LEIA-ME.txt")).Should().Contain("Período da solicitação (RDDV: cadastro): até 13/11/2025");
        }

        [Fact]
        public async Task Gerar_LeiaMe_SolicitanteAtribuidoEDepartamentoSaemPeloNome()
        {
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[12] = "Maria Exemplo";
            fonte.NomesUsuarios[7] = "Carlos Exemplo";
            fonte.NomesDepartamentos[3] = "Departamento Exemplo";
            var filtro = new FiltroExportacaoDto { IdSolicitante = 12, IdAtribuido = 7, IdDepartamento = 3 };

            using var pacote = await GerarAsync(fonte, filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("- Solicitante: Maria Exemplo\r\n");
            texto.Should().Contain("- Atribuído a: Carlos Exemplo\r\n");
            texto.Should().Contain("- Departamento: Departamento Exemplo\r\n");
            texto.Should().NotContain("Id do usuário").And.NotContain("(Id)");
            fonte.ChamadasBuscarNomes.Should().Be(1);
        }

        [Fact]
        public async Task Gerar_LeiaMe_IdSemNomeNaFonteSaiComoNumeroSozinho()
        {
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[7] = "   ";
            var filtro = new FiltroExportacaoDto { IdSolicitante = 12, IdAtribuido = 7, IdDepartamento = 3 };

            using var pacote = await GerarAsync(fonte, filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("- Solicitante: 12\r\n");
            texto.Should().Contain("- Atribuído a: 7\r\n");
            texto.Should().Contain("- Departamento: 3\r\n");
        }

        [Fact]
        public async Task Gerar_LeiaMe_NomeComQuebraDeLinhaSaiNumaLinhaSo()
        {
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[12] = "Maria\r\nExemplo\tSilva";
            var filtro = new FiltroExportacaoDto { IdSolicitante = 12 };

            using var pacote = await GerarAsync(fonte, filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("- Solicitante: Maria  Exemplo Silva\r\n");
        }

        [Fact]
        public async Task Gerar_LeiaMe_NomeSoDeControleSaiComoNumeroENomeComControleNoInicioSemEspacoSobrando()
        {
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[12] = "\u0001";
            fonte.NomesUsuarios[7] = "\u0001Maria";
            fonte.NomesDepartamentos[3] = "\u0001";
            fonte.NomesDepartamentos[4] = "\u0001Tecnologia";

            using var pacote = await GerarAsync(fonte, new FiltroExportacaoDto { IdSolicitante = 12, IdAtribuido = 7, IdDepartamento = 3 });
            using var pacoteComNome = await GerarAsync(fonte, new FiltroExportacaoDto { IdDepartamento = 4 });

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("- Solicitante: 12\r\n", "um nome só de caractere de controle não é nome");
            texto.Should().Contain("- Atribuído a: Maria\r\n", "o controle no início não deixa espaço sobrando");
            texto.Should().Contain("- Departamento: 3\r\n");
            Encoding.UTF8.GetString(pacoteComNome.Ler("LEIA-ME.txt")).Should().Contain("- Departamento: Tecnologia\r\n");
        }

        [Fact]
        public async Task Gerar_LeiaMe_SeparadoresDeLinhaEDeParagrafoSaemComoEspacoEFormatoEhRemovido()
        {
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[12] = "A" + (char)0x2028 + "B" + (char)0x2029 + "C" + (char)0x202E + "D";
            var filtro = new FiltroExportacaoDto
            {
                IdSolicitante = 12,
                NomeParceiro = "A" + (char)0x2028 + "B",
                DocumentoParceiro = "1" + (char)0x2029 + "2" + (char)0x202E + "3"
            };

            using var pacote = await GerarAsync(fonte, filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("- Solicitante: A B CD\r\n", "U+2028 e U+2029 viram espaço e U+202E (formato) é removido");
            texto.Should().Contain(": A B\r\n", "o texto livre do parceiro também sai numa linha só");
            texto.Should().Contain(": 1 23\r\n", "o documento do parceiro sai sem separador nem caractere de formato");
            texto.Should().NotContain(((char)0x2028).ToString()).And.NotContain(((char)0x2029).ToString())
                .And.NotContain(((char)0x202E).ToString());
        }

        [Fact]
        public async Task Gerar_LeiaMe_CaracteresDeFormatoSaemSemDeixarEspacoNemPartirOTexto()
        {
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[12] = "Forne\u00ADcedor";
            fonte.NomesUsuarios[7] = "Ana 👨\u200D👩\u200D👧";
            fonte.NomesDepartamentos[3] = "Fi\u200Bnan\u200Cças\u2060\uFEFF";
            var filtro = new FiltroExportacaoDto { IdSolicitante = 12, IdAtribuido = 7, IdDepartamento = 3 };

            using var pacote = await GerarAsync(fonte, filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain("- Solicitante: Fornecedor\r\n", "o hífen opcional é removido, não vira espaço");
            texto.Should().Contain("- Atribuído a: Ana 👨👩👧\r\n", "o ZWJ do emoji composto é removido sem inserir espaço");
            texto.Should().Contain("- Departamento: Finanças\r\n");
            texto.Should().NotContain("\u00AD").And.NotContain("\u200D").And.NotContain("\u200B").And.NotContain("\u200C")
                .And.NotContain("\u2060");
            texto.TrimStart('\uFEFF').Should().NotContain("\uFEFF", "só o BOM do início do arquivo pode ser U+FEFF");
        }

        [Fact]
        public async Task Gerar_LeiaMe_FiltrosDeTextoLivreSaemSemEspacoSobrandoNasPontas()
        {
            var comMarcas = new FiltroExportacaoDto
            {
                NumeroDocumento = "\u202ANF-9\u202C",
                NomeParceiro = "\u202BMaria Exemplo\u202C",
                DocumentoParceiro = "\u202A12.345.678/0001-90\u202C"
            };
            var comControles = new FiltroExportacaoDto
            {
                NumeroDocumento = "\u0001NF-9\t",
                NomeParceiro = "\r\nMaria Exemplo\u0001",
                DocumentoParceiro = "\u0001\u202A12.345.678/0001-90\u2028"
            };
            var soMarcas = new FiltroExportacaoDto
            {
                NumeroDocumento = "\u202A\u202C",
                NomeParceiro = "\u0001\u0002",
                DocumentoParceiro = "\u200B\u2028"
            };

            using var pacoteMarcas = await GerarAsync(FonteCompleta(), comMarcas);
            using var pacoteControles = await GerarAsync(FonteCompleta(), comControles);
            using var pacoteVazio = await GerarAsync(FonteCompleta(), soMarcas);

            foreach (var pacote in new[] { pacoteMarcas, pacoteControles })
            {
                var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
                texto.Should().Contain("- Nº do documento (só Solicitação): NF-9\r\n");
                texto.Should().Contain("- Nome do parceiro (RDDV: funcionário): Maria Exemplo\r\n");
                texto.Should().Contain("- CPF/CNPJ do parceiro (RDDV: CPF do funcionário): 12.345.678/0001-90\r\n");
            }

            var textoVazio = Encoding.UTF8.GetString(pacoteVazio.Ler("LEIA-ME.txt"));
            textoVazio.Should().NotContain("Nº do documento").And.NotContain("Nome do parceiro").And.NotContain("CPF/CNPJ do parceiro",
                "o filtro que fica vazio depois da limpeza some, como o filtro vazio ou só de espaços");
        }

        [Fact]
        public async Task Gerar_LeiaMe_IncluirAnexosSaiComInicialMaiuscula()
        {
            using var comAnexos = await GerarAsync(FonteCompleta(), new FiltroExportacaoDto { IncluirAnexos = true });
            using var semAnexos = await GerarAsync(FonteCompleta(), new FiltroExportacaoDto { IncluirAnexos = false });

            Encoding.UTF8.GetString(comAnexos.Ler("LEIA-ME.txt")).Should().Contain("- Incluir anexos: Sim\r\n");
            Encoding.UTF8.GetString(semAnexos.Ler("LEIA-ME.txt")).Should().Contain("- Incluir anexos: Não\r\n");
        }

        [Fact]
        public async Task Gerar_LeiaMe_SemIdsNoFiltroNaoTrazLinhasDeUsuarioNemDepartamento()
        {
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[1] = "Maria Exemplo";

            using var pacote = await GerarAsync(fonte, new FiltroExportacaoDto { IdSolicitante = 0 });

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().NotContain("Solicitante:").And.NotContain("Atribuído a:").And.NotContain("Departamento:");
        }

        [Fact]
        public async Task Gerar_ErroNaBuscaDosNomes_PropagaESemEscreverNada()
        {
            var fonte = FonteCompleta();
            fonte.ErroAoBuscarNomes = new InvalidOperationException("falha ao buscar os nomes");
            using var destino = new MemoryStream();

            var acao = async () => await CriarGerador(fonte).GerarAsync(1, new FiltroExportacaoDto { IdSolicitante = 12 }, destino, null, CancellationToken.None);

            await acao.Should().ThrowAsync<InvalidOperationException>().WithMessage("falha ao buscar os nomes");
            fonte.LeiturasDeConteudo.Should().Be(0, "a busca dos nomes acontece antes de qualquer anexo ser lido");
            destino.Length.Should().Be(0);
        }

        [Fact]
        public async Task Gerar_LeiaMe_ExplicaAExtracaoEListaOsFiltros()
        {
            var filtro = new FiltroExportacaoDto
            {
                TipoTitulo = TipoTituloExportacao.Solicitacao,
                DataVencimentoInicio = new DateTime(2026, 11, 1),
                DataVencimentoFim = new DateTime(2026, 11, 30),
                NomeParceiro = "Fictício"
            };

            using var pacote = await GerarAsync(FonteCompleta(), filtro, idExportacao: 7);

            var bytes = pacote.Ler("LEIA-ME.txt");
            bytes.Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
            var texto = Encoding.UTF8.GetString(bytes);
            texto.Should().Contain("extraia o arquivo ZIP");
            texto.Should().Contain("antes de abrir o Excel");
            texto.Should().Contain("Exportação nº 7");
            texto.Should().Contain("titulos.xlsx").And.Contain("indice.csv").And.Contain("indice.json");

            // A capa em PDF de cada pasta e o que o pacote diz sobre ela.
            texto.Should().Contain("00-CAPA-<código>.pdf");
            texto.Should().Contain("centro de custo, projeto e PCA");
            texto.Should().Contain("não conta como anexo");
            texto.Should().Contain("titulos[].capa");
            texto.Should().NotContain("uma pasta por título com anexos", "agora toda pasta de título tem a capa");

            texto.Should().Contain("- Tipo de título: Solicitação\r\n");
            texto.Should().Contain("- Período de vencimento: de 01/11/2026 a 30/11/2026\r\n");
            texto.Should().Contain("- Nome do parceiro (RDDV: funcionário): Fictício\r\n");
            texto.Should().MatchRegex(@"gerada em \d{2}/\d{2}/\d{4} \d{2}:\d{2}");
        }

        [Theory]
        [InlineData(TipoTituloExportacao.Ambos, "Ambos (Solicitações e RDDVs)")]
        [InlineData(TipoTituloExportacao.Solicitacao, "Solicitação")]
        [InlineData(TipoTituloExportacao.Rddv, "RDDV")]
        public async Task Gerar_LeiaMe_TipoDeTituloRepeteAsOpcoesDoFormulario(TipoTituloExportacao tipo, string opcao)
        {
            using var pacote = await GerarAsync(FonteCompleta(), new FiltroExportacaoDto { TipoTitulo = tipo });

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            texto.Should().Contain($"- Tipo de título: {opcao}\r\n");
            texto.Should().NotContain("somente").And.NotContain("solicitações e RDDVs\r\n");
        }

        [Fact]
        public async Task Gerar_LeiaMe_FiltrosUsadosRepetemLetraPorLetraOsRotulosDoFormulario()
        {
            // Rótulos de front-end/src/app/exportacoes/exportacoes.component.html (mat-label de cada campo).
            var fonte = FonteCompleta();
            fonte.NomesUsuarios[12] = "Maria Exemplo";
            fonte.NomesUsuarios[7] = "Carlos Exemplo";
            fonte.NomesDepartamentos[3] = "Departamento Exemplo";
            var filtro = new FiltroExportacaoDto
            {
                Codigo = 123,
                NumeroDocumento = "NF-9",
                DataSolicitacaoInicio = new DateTime(2026, 11, 1),
                DataSolicitacaoFim = new DateTime(2026, 11, 2),
                DataVencimentoInicio = new DateTime(2026, 11, 3),
                DataVencimentoFim = new DateTime(2026, 11, 4),
                DataAprovacaoFinanceiroInicio = new DateTime(2026, 11, 5),
                DataAprovacaoFinanceiroFim = new DateTime(2026, 11, 6),
                IdSolicitante = 12,
                IdAtribuido = 7,
                IdDepartamento = 3,
                StatusGestor = 1,
                StatusFinanceiro = 2,
                StatusContabil = 3,
                NomeParceiro = "Fictício",
                DocumentoParceiro = "123",
                TipoSolicitacao = 3,
                TipoPagamento = 2,
                FormaPagamento = 1,
                TipoRelatorio = 2,
                IncluirAnexos = false
            };

            using var pacote = await GerarAsync(fonte, filtro);

            var texto = Encoding.UTF8.GetString(pacote.Ler("LEIA-ME.txt"));
            var linhas = texto[(texto.IndexOf("Filtros usados:\r\n", StringComparison.Ordinal) + "Filtros usados:\r\n".Length)..]
                .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            linhas.Should().Equal(
                "- Tipo de título: Ambos (Solicitações e RDDVs)",
                "- Código: 123",
                "- Nº do documento (só Solicitação): NF-9",
                "- Período da solicitação (RDDV: cadastro): de 01/11/2026 a 02/11/2026",
                "- Período de vencimento: de 03/11/2026 a 04/11/2026",
                "- Período de aprovação do financeiro: de 05/11/2026 a 06/11/2026",
                "- Solicitante: Maria Exemplo",
                "- Atribuído a: Carlos Exemplo",
                "- Departamento: Departamento Exemplo",
                "- Status gestor: Aguardando Autorização",
                "- Status financeiro: Autorizado",
                "- Status contábil: Negado",
                "- Nome do parceiro (RDDV: funcionário): Fictício",
                "- CPF/CNPJ do parceiro (RDDV: CPF do funcionário): 123",
                "- Tipo de solicitação (só Solicitação): Movimento Almoxarifado",
                "- Tipo de pagamento (só Solicitação): Internacional",
                "- Forma de pagamento (só Solicitação): Boleto",
                "- Tipo de relatório (só RDDV): Prestação de Contas",
                "- Incluir anexos: Não");
            foreach (var antigo in new[]
            {
                "Código (Id do título)", "Data de vencimento", "Data de aprovação do financeiro", "Parceiro ou funcionário contém",
                "Documento do parceiro ou CPF contém", "Tipo de relatório do RDDV", "Anexos incluídos", "contém"
            })
            {
                texto.Should().NotContain(antigo);
            }
        }

        /// <summary>
        /// Conteúdo decodificado de cada página de um PDF (os operadores de desenho, com o texto como números de glifos da
        /// fonte embutida). Duas capas feitas com os mesmos dados dão o mesmo conteúdo, mesmo que os bytes do arquivo
        /// difiram por causa do identificador aleatório do PDF.
        /// </summary>
        private static List<string> ConteudoDasPaginas(byte[] pdf)
        {
            using var documento = PdfReader.Open(new MemoryStream(pdf), PdfDocumentOpenMode.Import);
            var paginas = new List<string>();
            foreach (var pagina in documento.Pages)
            {
                var conteudo = pagina.Contents.CreateSingleContent();
                paginas.Add(Encoding.Latin1.GetString(conteudo.Stream.UnfilteredValue));
            }

            return paginas;
        }

        private static List<string> Cabecalho(IXLWorksheet aba) =>
            aba.Row(1).CellsUsed().Select(c => c.GetString()).ToList();

        private static IXLCell Celula(IXLWorksheet aba, int linha, string coluna)
        {
            var indice = Cabecalho(aba).IndexOf(coluna);
            indice.Should().BeGreaterThanOrEqualTo(0, $"a coluna '{coluna}' existe na aba {aba.Name}");
            return aba.Cell(linha, indice + 1);
        }

        private static int LinhaPorValor(IXLWorksheet aba, string valor, string coluna = "Código")
        {
            var indice = Cabecalho(aba).IndexOf(coluna) + 1;
            var ultima = aba.LastRowUsed()!.RowNumber();
            for (int linha = 2; linha <= ultima; linha++)
            {
                if (aba.Cell(linha, indice).GetString() == valor)
                {
                    return linha;
                }
            }

            throw new InvalidOperationException($"Valor '{valor}' não encontrado na coluna '{coluna}' da aba {aba.Name}.");
        }

        private static List<string> LinhasCsv(byte[] bytes)
        {
            var texto = new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
            return texto.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        private static List<string> DividirCsv(string linha)
        {
            var campos = new List<string>();
            var atual = new StringBuilder();
            bool entreAspas = false;
            for (int i = 0; i < linha.Length; i++)
            {
                char c = linha[i];
                if (entreAspas)
                {
                    if (c == '"' && i + 1 < linha.Length && linha[i + 1] == '"')
                    {
                        atual.Append('"');
                        i++;
                    }
                    else if (c == '"')
                    {
                        entreAspas = false;
                    }
                    else
                    {
                        atual.Append(c);
                    }
                }
                else if (c == '"')
                {
                    entreAspas = true;
                }
                else if (c == ';')
                {
                    campos.Add(atual.ToString());
                    atual.Clear();
                }
                else
                {
                    atual.Append(c);
                }
            }

            campos.Add(atual.ToString());
            return campos;
        }
    }
}
