using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Ares.PagueAres.Application.Configuration;
using Ares.PagueAres.Application.Exportacao.Capa;
using Ares.PagueAres.Domain.Dtos.Exportacao;
using Ares.PagueAres.Domain.Enums;
using Ares.PagueAres.Domain.Exportacao;
using Microsoft.Extensions.Options;

namespace Ares.PagueAres.Application.Exportacao
{
    /// <summary>
    /// Gera o pacote ZIP da exportação (contrato C2) direto no stream de destino: primeiro, título a título, a capa em PDF
    /// (<c>&lt;código&gt;/00-CAPA-&lt;código&gt;.pdf</c>, só com anexos incluídos) e os anexos, lidos um a um da fonte e
    /// decodificados em blocos (com tamanho e SHA-256 calculados na escrita); depois a planilha <c>titulos.xlsx</c>, os índices
    /// <c>indice.csv</c> e <c>indice.json</c> e o <c>LEIA-ME.txt</c>. A capa não é anexo: não entra nos totais, no limite de
    /// bytes, no <c>indice.csv</c> nem na aba Anexos, e é registrada só em <c>titulos[].capa</c> do <c>indice.json</c>. Em
    /// memória ficam só os metadados, um anexo e uma capa (dezenas de KB) por vez.
    /// </summary>
    public sealed class GeradorPacoteExportacao : IGeradorPacoteExportacao
    {
        public const string ArquivoPlanilha = "titulos.xlsx";
        public const string ArquivoIndiceCsv = "indice.csv";
        public const string ArquivoIndiceJson = "indice.json";
        public const string ArquivoLeiaMe = "LEIA-ME.txt";

        private static readonly byte[] BomUtf8 = [0xEF, 0xBB, 0xBF];

        private readonly IFonteExportacao _fonte;
        private readonly ExportacaoSettings _settings;
        private readonly FusoExportacao _fuso;

        public GeradorPacoteExportacao(IFonteExportacao fonte, IOptions<ExportacaoSettings> settings, FusoExportacao fuso)
        {
            _fonte = fonte;
            _settings = settings.Value;
            _fuso = fuso;
        }

        private sealed record TituloPlanejado(string Codigo, TipoTituloExportacao Tipo, int Id);

        private sealed record AnexoPlanejado(AnexoExportacao Anexo, string TipoDocumento, string Arquivo, string Caminho);

        public async Task<ResultadoPacoteExportacao> GerarAsync(int idExportacao, FiltroExportacaoDto filtro, Stream destino,
            IProgress<ProgressoExportacao>? progresso, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(filtro);
            ArgumentNullException.ThrowIfNull(destino);

            // A hora do LEIA-ME e do índice segue o fuso configurado (padrão: Brasília), não o do processo.
            var agora = _fuso.Agora();
            var geradoEm = new DateTimeOffset(agora.Year, agora.Month, agora.Day, agora.Hour, agora.Minute, agora.Second, agora.Offset);

            IReadOnlyList<SolicitacaoExportacao> solicitacoes = filtro.TipoTitulo == TipoTituloExportacao.Rddv
                ? []
                : await _fonte.ListarSolicitacoesAsync(filtro, ct);
            IReadOnlyList<RddvExportacao> rddvs = filtro.TipoTitulo == TipoTituloExportacao.Solicitacao
                ? []
                : await _fonte.ListarRddvsAsync(filtro, ct);

            // Os nomes do LEIA-ME são lidos junto das demais leituras, antes de qualquer entrada do ZIP; um erro aqui falha o job.
            var nomesFiltro = await _fonte.BuscarNomesDoFiltroAsync(filtro, ct);

            var idsRddv = rddvs.Select(r => r.Id).Distinct().ToList();
            IReadOnlyList<DespesaRddvExportacao> despesas = idsRddv.Count == 0
                ? []
                : await _fonte.ListarDespesasAsync(idsRddv, ct);

            // O código (e, com ele, o nome da pasta) é sempre recalculado a partir do tipo e do id, para que o caminho
            // das entradas não dependa de texto vindo da fonte. A ordem é a dos índices: por código.
            var titulos = solicitacoes.Select(s => (Tipo: TipoTituloExportacao.Solicitacao, s.Id))
                .Concat(rddvs.Select(r => (Tipo: TipoTituloExportacao.Rddv, r.Id)))
                .Distinct()
                .Select(t => new TituloPlanejado(CodigoTitulo.Formatar(t.Tipo, t.Id), t.Tipo, t.Id))
                .OrderBy(t => t.Codigo, StringComparer.Ordinal)
                .ToList();

            var anexosPorTitulo = filtro.IncluirAnexos
                ? await PlanejarAnexosAsync(titulos, ct)
                : new Dictionary<string, List<AnexoPlanejado>>(StringComparer.Ordinal);

            // A capa mostra o registro do título e, na solicitação, os anexos listados. Os registros entram pelo código recalculado,
            // o mesmo da pasta, e as despesas pelo id do RDDV.
            var solicitacoesPorCodigo = solicitacoes
                .GroupBy(s => CodigoTitulo.Formatar(TipoTituloExportacao.Solicitacao, s.Id), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var rddvsPorCodigo = rddvs
                .GroupBy(r => CodigoTitulo.Formatar(TipoTituloExportacao.Rddv, r.Id), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var despesasPorRddv = despesas.ToLookup(d => d.IdRddv);
            var rodapeCapa = new RodapeCapa(idExportacao, geradoEm, _fuso.Rotulo(geradoEm));

            var arquivos = new List<ArquivoPacoteExportacao>();
            var capas = new Dictionary<string, CapaPacoteExportacao>(StringComparer.Ordinal);
            var quantidadePorTitulo = new Dictionary<string, int>(StringComparer.Ordinal);
            long bytesAnexos = 0;
            long limiteBytes = _settings.MaxBytesPorExportacao;
            int processados = 0;

            progresso?.Report(new ProgressoExportacao(0, titulos.Count));

            using (var zip = new ZipArchive(destino, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                foreach (var titulo in titulos)
                {
                    anexosPorTitulo.TryGetValue(titulo.Codigo, out var planejados);

                    if (filtro.IncluirAnexos)
                    {
                        // A capa é a primeira entrada da pasta do título, antes dos anexos. Só usa metadados: nunca lê conteúdo de
                        // anexo. Um anexo listado que some antes da leitura (veja EscreverAnexoAsync) continua citado na capa:
                        // ela mostra o registro de quando o pacote foi planejado, e a capa já foi escrita nesse ponto.
                        ct.ThrowIfCancellationRequested();

                        var anexosDaCapa = planejados is null ? [] : planejados.Select(p => p.Anexo).ToList();
                        capas[titulo.Codigo] = await EscreverCapaAsync(zip, titulo, solicitacoesPorCodigo, rddvsPorCodigo, despesasPorRddv,
                            anexosDaCapa, rodapeCapa, ct);
                    }

                    if (planejados is not null)
                    {
                        foreach (var planejado in planejados)
                        {
                            ct.ThrowIfCancellationRequested();

                            var arquivo = await EscreverAnexoAsync(zip, titulo, planejado, hash, ct);
                            if (arquivo is null)
                            {
                                continue;
                            }

                            bytesAnexos += arquivo.TamanhoBytes;
                            if (limiteBytes > 0 && bytesAnexos > limiteBytes)
                            {
                                throw new ExportacaoException(
                                    $"A exportação passou do limite de {FormatarTamanho(limiteBytes)} de anexos por pacote. " +
                                    "Gere de novo com filtros menores, por exemplo um período mais curto.");
                            }

                            arquivos.Add(arquivo);
                        }
                    }

                    processados++;
                    progresso?.Report(new ProgressoExportacao(processados, titulos.Count));
                }

                ct.ThrowIfCancellationRequested();

                foreach (var arquivo in arquivos)
                {
                    quantidadePorTitulo[arquivo.CodigoTitulo] = quantidadePorTitulo.GetValueOrDefault(arquivo.CodigoTitulo) + 1;
                }

                // Tem pasta no pacote o título com capa ou com anexos; a planilha liga o código a ela, e o índice grava a pasta.
                var titulosComPasta = titulos
                    .Where(t => capas.ContainsKey(t.Codigo) || quantidadePorTitulo.ContainsKey(t.Codigo))
                    .Select(t => t.Codigo)
                    .ToHashSet(StringComparer.Ordinal);

                // O ClosedXML monta a planilha inteira em memória (só metadados, sem anexos) e precisa de um stream
                // com posicionamento para salvar; a entrada do ZIP não tem, então a planilha passa por um buffer.
                using (var planilha = new MemoryStream())
                {
                    PlanilhaExportacao.Escrever(planilha, solicitacoes, rddvs, despesas, arquivos, titulosComPasta);
                    planilha.Position = 0;
                    await using var entrada = zip.CreateEntry(ArquivoPlanilha, CompressionLevel.Fastest).Open();
                    await planilha.CopyToAsync(entrada, ct);
                }

                await using (var entrada = zip.CreateEntry(ArquivoIndiceCsv, CompressionLevel.Fastest).Open())
                {
                    await IndiceExportacao.EscreverCsvAsync(entrada, arquivos, ct);
                }

                var totais = new TotaisPacoteExportacao(solicitacoes.Count, rddvs.Count, despesas.Count, arquivos.Count, bytesAnexos);
                var titulosIndice = titulos
                    .Select(t => new TituloPacoteExportacao(t.Codigo, t.Tipo, t.Id, quantidadePorTitulo.GetValueOrDefault(t.Codigo),
                        capas.GetValueOrDefault(t.Codigo)))
                    .ToList();

                await using (var entrada = zip.CreateEntry(ArquivoIndiceJson, CompressionLevel.Fastest).Open())
                {
                    await IndiceExportacao.EscreverJsonAsync(entrada, idExportacao, geradoEm, filtro, totais, titulosIndice, arquivos, ct);
                }

                await using (var entrada = zip.CreateEntry(ArquivoLeiaMe, CompressionLevel.Fastest).Open())
                {
                    await entrada.WriteAsync(BomUtf8, ct);
                    await entrada.WriteAsync(new UTF8Encoding(false).GetBytes(MontarLeiaMe(idExportacao, geradoEm, _fuso.Rotulo(geradoEm), filtro, nomesFiltro, totais)), ct);
                }
            }

            return new ResultadoPacoteExportacao(titulos.Count, arquivos.Count, bytesAnexos);
        }

        /// <summary>
        /// Lista os metadados dos anexos e define o nome de cada um dentro da pasta do título: monta pelo rótulo e
        /// pelo nome original (na ordem de envio, para o primeiro ficar sem sufixo), deduplica e ordena pelo nome final.
        /// </summary>
        private async Task<Dictionary<string, List<AnexoPlanejado>>> PlanejarAnexosAsync(List<TituloPlanejado> titulos, CancellationToken ct)
        {
            var resultado = new Dictionary<string, List<AnexoPlanejado>>(StringComparer.Ordinal);

            foreach (var tipo in new[] { TipoTituloExportacao.Solicitacao, TipoTituloExportacao.Rddv })
            {
                var ids = titulos.Where(t => t.Tipo == tipo).Select(t => t.Id).ToList();
                if (ids.Count == 0)
                {
                    continue;
                }

                var idsExportados = ids.ToHashSet();
                var anexos = await _fonte.ListarAnexosAsync(tipo, ids, ct);

                foreach (var grupo in anexos.Where(a => idsExportados.Contains(a.IdTitulo)).DistinctBy(a => a.IdAnexo).GroupBy(a => a.IdTitulo))
                {
                    var codigo = CodigoTitulo.Formatar(tipo, grupo.Key);
                    var ordenados = grupo.OrderBy(a => a.IdAnexo).ToList();
                    var nomes = NomesPacote.Deduplicar(
                        ordenados.Select(a => NomesPacote.MontarNomeAnexo(a.TipoDocumento, a.NomeOriginal, a.IdAnexo)));

                    resultado[codigo] = ordenados
                        .Select((a, i) => new AnexoPlanejado(a, RotuloTipoDocumento(a.TipoDocumento), nomes[i], NomesPacote.CaminhoEntrada(codigo, nomes[i])))
                        .OrderBy(p => p.Arquivo, StringComparer.Ordinal)
                        .ToList();
                }
            }

            return resultado;
        }

        /// <summary>
        /// Gera a capa em PDF do título (Solicitação ou RDDV) e a escreve como a primeira entrada da pasta dele. Devolve o
        /// registro da capa (arquivo, caminho, tamanho e SHA-256 dos bytes gravados) para o <c>indice.json</c>; ela nunca é
        /// somada aos anexos.
        /// </summary>
        private async Task<CapaPacoteExportacao> EscreverCapaAsync(ZipArchive zip, TituloPlanejado titulo,
            IReadOnlyDictionary<string, SolicitacaoExportacao> solicitacoes, IReadOnlyDictionary<string, RddvExportacao> rddvs,
            ILookup<int, DespesaRddvExportacao> despesasPorRddv, IReadOnlyList<AnexoExportacao> anexosDoTitulo, RodapeCapa rodape,
            CancellationToken ct)
        {
            var bytes = titulo.Tipo == TipoTituloExportacao.Solicitacao
                ? CapaExportacao.GerarSolicitacao(solicitacoes[titulo.Codigo], anexosDoTitulo, rodape)
                : CapaExportacao.GerarRddv(rddvs[titulo.Codigo], despesasPorRddv[titulo.Id].ToList(), rodape);

            var arquivo = CapaExportacao.NomeArquivo(titulo.Codigo);
            var caminho = NomesPacote.CaminhoEntrada(titulo.Codigo, arquivo);
            await using (var entrada = zip.CreateEntry(caminho, CompressionLevel.Fastest).Open())
            {
                await entrada.WriteAsync(bytes, ct);
            }

            return new CapaPacoteExportacao(arquivo, caminho, bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        /// <summary>
        /// Lê um anexo da fonte e o escreve no ZIP. Devolve <c>null</c> quando o anexo deixou de existir entre a listagem
        /// e a leitura (ele fica fora do pacote, dos índices e da planilha).
        /// </summary>
        private async Task<ArquivoPacoteExportacao?> EscreverAnexoAsync(ZipArchive zip, TituloPlanejado titulo, AnexoPlanejado planejado,
            IncrementalHash hash, CancellationToken ct)
        {
            var conteudo = await _fonte.LerConteudoBase64Async(titulo.Tipo, planejado.Anexo.IdAnexo, ct);
            if (conteudo is null)
            {
                return null;
            }

            long tamanho;
            await using (var entrada = zip.CreateEntry(planejado.Caminho, CompressionLevel.Fastest).Open())
            {
                try
                {
                    tamanho = await DecodificadorBase64.DecodificarAsync(conteudo, entrada, hash, ct);
                }
                catch (FormatException)
                {
                    throw new ExportacaoException(
                        $"O anexo {NomeParaMensagem(planejado)} do título {titulo.Codigo} está corrompido e não pôde ser exportado.");
                }
            }

            return new ArquivoPacoteExportacao(
                titulo.Codigo, titulo.Tipo, planejado.TipoDocumento, planejado.Anexo.NomeOriginal ?? "",
                planejado.Arquivo, planejado.Caminho, tamanho, Convert.ToHexStringLower(hash.GetHashAndReset()),
                planejado.Anexo.DataCriacao);
        }

        private static string RotuloTipoDocumento(string? tipoDocumento) =>
            string.IsNullOrWhiteSpace(tipoDocumento) ? NomesPacote.RotuloPadrao : tipoDocumento.Trim();

        private static string NomeParaMensagem(AnexoPlanejado planejado)
        {
            var nome = NomesPacote.Sanitizar(planejado.Anexo.NomeOriginal);
            if (nome.Length == 0)
            {
                nome = planejado.Arquivo;
            }

            if (nome.Length > NomesPacote.TamanhoMaximoNome)
            {
                int corte = char.IsHighSurrogate(nome[NomesPacote.TamanhoMaximoNome - 1]) ? NomesPacote.TamanhoMaximoNome - 1 : NomesPacote.TamanhoMaximoNome;
                nome = nome[..corte];
            }

            return nome;
        }

        private static string FormatarTamanho(long bytes)
        {
            const double Gib = 1024d * 1024 * 1024;
            const double Mib = 1024d * 1024;

            static string Numero(double valor) => valor.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ',');

            if (bytes >= Gib)
            {
                return Numero(bytes / Gib) + " GB";
            }

            if (bytes >= Mib)
            {
                return Numero(bytes / Mib) + " MB";
            }

            return bytes.ToString(CultureInfo.InvariantCulture) + " bytes";
        }

        private static string MontarLeiaMe(int idExportacao, DateTimeOffset geradoEm, string rotuloFuso, FiltroExportacaoDto filtro,
            NomesFiltroExportacao nomesFiltro, TotaisPacoteExportacao totais)
        {
            var texto = new StringBuilder();
            texto.Append("PagueAres - Exportação de títulos com anexos\r\n");
            texto.Append(CultureInfo.InvariantCulture, $"Exportação nº {idExportacao}, gerada em {geradoEm:dd/MM/yyyy HH:mm} ({rotuloFuso}).\r\n");
            texto.Append("\r\n");
            texto.Append("IMPORTANTE: extraia o arquivo ZIP inteiro para uma pasta antes de abrir o Excel. Os links da\r\n");
            texto.Append("planilha apontam para as pastas e os anexos extraídos e só funcionam depois da extração.\r\n");
            texto.Append("\r\n");
            texto.Append("O que há neste pacote:\r\n");
            texto.Append("- titulos.xlsx: planilha com as abas Solicitações, RDDVs, Despesas dos RDDVs e Anexos.\r\n");
            texto.Append("- indice.csv: lista dos anexos (separada por ponto e vírgula), com o tamanho e o SHA-256 de cada arquivo.\r\n");
            texto.Append("- indice.json: o mesmo índice em JSON, com os filtros usados, os totais e todos os títulos exportados.\r\n");
            texto.Append("- Pastas SOL-xxxxxx (solicitações) e RDDV-xxxxxx (RDDVs): com a opção \"Incluir anexos\" marcada, uma pasta\r\n");
            texto.Append("  por título, com a capa e os anexos dele; o nome de cada anexo começa pelo tipo de documento.\r\n");
            texto.Append("- 00-CAPA-<código>.pdf, o primeiro arquivo de cada pasta: a capa do título, com a tela da solicitação ou do\r\n");
            texto.Append("  RDDV (inclusive centro de custo, projeto e PCA). A capa não conta como anexo: não entra no indice.csv, na\r\n");
            texto.Append("  aba Anexos da planilha nem nos totais. O indice.json a lista em titulos[].capa, com o tamanho e o SHA-256.\r\n");
            texto.Append("- LEIA-ME.txt: este arquivo.\r\n");
            texto.Append("\r\n");
            texto.Append("Para conferir a integridade de um anexo, compare o SHA-256 do índice com o do arquivo\r\n");
            texto.Append("(no Windows: certutil -hashfile \"<arquivo>\" SHA256).\r\n");
            texto.Append("\r\n");
            texto.Append(CultureInfo.InvariantCulture,
                $"Totais: {totais.Solicitacoes} solicitação(ões), {totais.Rddvs} RDDV(s), {totais.Despesas} despesa(s) de RDDV, " +
                $"{totais.Anexos} anexo(s) ({FormatarTamanho(totais.BytesAnexos)}).\r\n");
            texto.Append("\r\n");
            texto.Append("Filtros usados:\r\n");
            foreach (var linha in DescreverFiltros(filtro, nomesFiltro))
            {
                texto.Append("- ").Append(linha).Append("\r\n");
            }

            return texto.ToString();
        }

        private static IEnumerable<string> DescreverFiltros(FiltroExportacaoDto f, NomesFiltroExportacao nomes)
        {
            // Os rótulos repetem, letra por letra, os mat-label de front-end/src/app/exportacoes/exportacoes.component.html, e as
            // opções repetem as de front-end/src/app/exportacoes/exportacoes.component.ts. Mudar um lado exige mudar o outro e o
            // teste Gerar_LeiaMe_FiltrosUsadosRepetemLetraPorLetraOsRotulosDoFormulario.
            yield return "Tipo de título: " + f.TipoTitulo switch
            {
                TipoTituloExportacao.Solicitacao => "Solicitação",
                TipoTituloExportacao.Rddv => "RDDV",
                _ => "Ambos (Solicitações e RDDVs)"
            };

            if (f.Codigo is > 0) yield return $"Código: {f.Codigo}";
            // Texto livre: o que sobra vazio depois da limpeza (só controles ou marcas) some, como o filtro vazio ou só de espaços.
            var numeroDocumento = TextoLivre(f.NumeroDocumento);
            if (numeroDocumento.Length > 0) yield return $"Nº do documento (só Solicitação): {numeroDocumento}";

            var periodo = Periodo(f.DataSolicitacaoInicio, f.DataSolicitacaoFim);
            if (periodo is not null) yield return "Período da solicitação (RDDV: cadastro): " + periodo;
            periodo = Periodo(f.DataVencimentoInicio, f.DataVencimentoFim);
            if (periodo is not null) yield return "Período de vencimento: " + periodo;
            periodo = Periodo(f.DataAprovacaoFinanceiroInicio, f.DataAprovacaoFinanceiroFim);
            if (periodo is not null) yield return "Período de aprovação do financeiro: " + periodo;

            // O nome vem da fonte; sem nome (Id inexistente ou nome vazio), o número sozinho.
            if (f.IdSolicitante is > 0) yield return $"Solicitante: {NomeOuNumero(nomes.Solicitante, f.IdSolicitante.Value)}";
            if (f.IdAtribuido is > 0) yield return $"Atribuído a: {NomeOuNumero(nomes.AtribuidoA, f.IdAtribuido.Value)}";
            if (f.IdDepartamento is > 0) yield return $"Departamento: {NomeOuNumero(nomes.Departamento, f.IdDepartamento.Value)}";
            if (f.StatusGestor is > 0) yield return $"Status gestor: {RotulosExportacao.StatusGestor(f.StatusGestor)}";
            if (f.StatusFinanceiro is > 0) yield return $"Status financeiro: {RotulosExportacao.StatusFinanceiro(f.StatusFinanceiro)}";
            if (f.StatusContabil is > 0) yield return $"Status contábil: {RotulosExportacao.StatusContabil(f.StatusContabil)}";
            var nomeParceiro = TextoLivre(f.NomeParceiro);
            if (nomeParceiro.Length > 0) yield return $"Nome do parceiro (RDDV: funcionário): {nomeParceiro}";
            var documentoParceiro = TextoLivre(f.DocumentoParceiro);
            if (documentoParceiro.Length > 0) yield return $"CPF/CNPJ do parceiro (RDDV: CPF do funcionário): {documentoParceiro}";
            if (f.TipoSolicitacao is > 0) yield return $"Tipo de solicitação (só Solicitação): {RotulosExportacao.TipoSolicitacao(f.TipoSolicitacao.Value)}";
            if (f.TipoPagamento is > 0) yield return $"Tipo de pagamento (só Solicitação): {RotulosExportacao.TipoPagamento(f.TipoPagamento.Value)}";
            if (f.FormaPagamento is > 0) yield return $"Forma de pagamento (só Solicitação): {RotulosExportacao.FormaPagamento(f.FormaPagamento.Value)}";
            if (f.TipoRelatorio is > 0) yield return $"Tipo de relatório (só RDDV): {RotulosExportacao.TipoRelatorio(f.TipoRelatorio.Value)}";

            // O formulário tem uma caixa de seleção, sem texto de valor: o Sim/Não é do LEIA-ME e repete o da coluna Filtros
            // da lista de exportações do front-end (exportacoes.component.ts).
            yield return "Incluir anexos: " + (f.IncluirAnexos ? "Sim" : "Não");
        }

        private static string TextoLivre(string? texto) =>
            string.IsNullOrWhiteSpace(texto) ? "" : TextoEmLinha(texto);

        private static string NomeOuNumero(string? nome, int id)
        {
            // Um nome só de controle ou de marcas de formato fica vazio em TextoEmLinha (que já apara); sem nome vale o número.
            var texto = string.IsNullOrWhiteSpace(nome) ? "" : TextoEmLinha(nome);
            return texto.Length > 0 ? texto : id.ToString(CultureInfo.InvariantCulture);
        }

        private static string? Periodo(DateTime? inicio, DateTime? fim)
        {
            static string Data(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

            return (inicio, fim) switch
            {
                ({ } i, { } f) => $"de {Data(i)} a {Data(f)}",
                ({ } i, null) => $"a partir de {Data(i)}",
                (null, { } f) => $"até {Data(f)}",
                _ => null
            };
        }

        /// <summary>
        /// Texto informado pelo usuário, numa linha só e sem caracteres de controle. Os controles e os separadores de linha e
        /// de parágrafo do Unicode (U+2028, U+2029) viram espaço. Os caracteres de formato (categoria Format: hífen
        /// opcional U+00AD, espaço de largura zero e marcas de direção U+200B a U+200F e U+202A a U+202E, U+2060, U+FEFF,
        /// o ZWJ de emoji composto etc.) são removidos, e não trocados por espaço, porque não têm largura própria: trocá-los
        /// partiria palavras ("Forne\u00ADcedor") e emojis compostos. As marcas de direção, como U+202E, que inverte o sentido
        /// da escrita, poderiam embaralhar a linha em quem lê o LEIA-ME. O espaço das pontas é aparado depois da troca e da
        /// remoção, para que um controle ou uma marca na ponta não deixe espaço sobrando. A checagem é por <see cref="char"/>:
        /// caracteres de formato do plano suplementar (pares substitutos), como as tags U+E0020 a U+E007F, não são tratados.
        /// </summary>
        private static string TextoEmLinha(string texto)
        {
            var resultado = new StringBuilder(texto.Length);
            foreach (var c in texto)
            {
                if (EhCaractereDeFormato(c))
                {
                    continue;
                }

                resultado.Append(EhCaractereDeLinhaOuControle(c) ? ' ' : c);
            }

            return resultado.ToString().Trim();
        }

        private static bool EhCaractereDeFormato(char c) =>
            char.GetUnicodeCategory(c) == UnicodeCategory.Format;

        private static bool EhCaractereDeLinhaOuControle(char c) =>
            char.IsControl(c)
            || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
    }
}
