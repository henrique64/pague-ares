using PdfSharp.Fonts;

namespace Ares.PagueAres.Application.Exportacao.Capa
{
    /// <summary>
    /// Resolvedor de fontes do PDFsharp para a capa: qualquer família pedida (inclusive o "Arial" padrão do MigraDoc)
    /// resolve para a Roboto embutida no assembly; negrito usa o arquivo de peso 700 e itálico é simulado.
    /// <para>
    /// A imagem <c>aspnet:10.0</c> (Linux) da API não tem fontes instaladas, e o build Core do PDFsharp não acha fonte
    /// nenhuma sem um resolvedor. O mesmo resolvedor vale no Windows (sem cair nas fontes do sistema), para que os testes
    /// locais exercitem o mesmo caminho do contêiner.
    /// </para>
    /// </summary>
    /// <remarks>
    /// A Roboto embutida é a completa (release oficial 2.138, veja <c>Recursos/LICENCAS.md</c>), e não o subconjunto latino
    /// do front-end: cobre os alfabetos latino (inclusive <c>Ł</c>, <c>ź</c>, <c>Ş</c>), grego e cirílico. Não há fonte de
    /// reserva: chinês, japonês, coreano, outros alfabetos fora desses e emoji saem como quadrados.
    /// </remarks>
    public sealed class ResolvedorFontesCapa : IFontResolver
    {
        /// <summary>Nome da família que o renderizador pede; qualquer outro nome dá o mesmo resultado.</summary>
        public const string Familia = "Roboto";

        internal const string FaceRegular = "Roboto-Regular";
        internal const string FaceNegrito = "Roboto-Bold";

        private const string RecursoRegular = "Ares.PagueAres.Capa.Roboto-Regular.ttf";
        private const string RecursoNegrito = "Ares.PagueAres.Capa.Roboto-Bold.ttf";

        private static readonly Lazy<byte[]> BytesRegular = new(() => RecursosCapa.Ler(RecursoRegular));
        private static readonly Lazy<byte[]> BytesNegrito = new(() => RecursosCapa.Ler(RecursoNegrito));

        // Registro único no processo. GlobalFontSettings.FontResolver é global e não pode ser trocado depois do primeiro
        // uso de fonte; o Lazy com ExecutionAndPublication garante uma única execução mesmo com testes e jobs em paralelo.
        private static readonly Lazy<ResolvedorFontesCapa> Registro =
            new(Registrar, LazyThreadSafetyMode.ExecutionAndPublication);

        private ResolvedorFontesCapa()
        {
        }

        /// <summary>
        /// Registra o resolvedor em <see cref="GlobalFontSettings.FontResolver"/> uma vez por processo. Idempotente: se já
        /// houver um <see cref="ResolvedorFontesCapa"/> registrado, não faz nada.
        /// </summary>
        /// <exception cref="InvalidOperationException">Outro resolvedor de fontes já está registrado no processo.</exception>
        public static void GarantirRegistro() => _ = Registro.Value;

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) =>
            new(bold ? FaceNegrito : FaceRegular, mustSimulateBold: false, mustSimulateItalic: italic);

        public byte[]? GetFont(string faceName) => faceName switch
        {
            FaceRegular => BytesRegular.Value,
            FaceNegrito => BytesNegrito.Value,
            _ => null
        };

        private static ResolvedorFontesCapa Registrar()
        {
            var atual = GlobalFontSettings.FontResolver;
            if (atual is ResolvedorFontesCapa existente)
            {
                return existente;
            }

            if (atual is not null)
            {
                throw new InvalidOperationException(
                    $"Já existe outro resolvedor de fontes do PDFsharp registrado neste processo ({atual.GetType().FullName}). " +
                    "A capa em PDF da exportação precisa do ResolvedorFontesCapa, que serve a fonte Roboto embutida; " +
                    "como o PDFsharp só aceita um resolvedor por processo, unifique os dois.");
            }

            var novo = new ResolvedorFontesCapa();
            GlobalFontSettings.FontResolver = novo;
            return novo;
        }
    }

    /// <summary>Leitura dos recursos embutidos da capa (fontes e logo), declarados no <c>.csproj</c> com <c>LogicalName</c>.</summary>
    internal static class RecursosCapa
    {
        public static byte[] Ler(string nomeLogico)
        {
            var assembly = typeof(RecursosCapa).Assembly;
            using var stream = assembly.GetManifestResourceStream(nomeLogico)
                ?? throw new InvalidOperationException($"Recurso embutido \"{nomeLogico}\" não encontrado em {assembly.GetName().Name}.");
            using var memoria = new MemoryStream();
            stream.CopyTo(memoria);
            return memoria.ToArray();
        }
    }
}
