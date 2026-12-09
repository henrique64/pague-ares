# g2-fontes: páginas do pacote gerado (fotos do grupo g2 e passos do vídeo)

O pacote da exportação (ZIP) não é uma tela do app. As fotos do grupo `g2` e as cenas do vídeo que mostram o pacote saem
de páginas HTML montadas a partir de um pacote **real**, gerado pela API local com o usuário FIN fictício da semente.

- `paginas/`: as páginas prontas (versionadas; ~100 KB de texto mais ~350 KB das duas imagens das capas). Nenhum anexo, nenhum
  ZIP, nenhum PDF, nenhuma chamada de rede. Abrem por `file://`; o elemento a fotografar é `#janela`. Dados 100% fictícios (semente), conferidos contra
  `fontes/proibidos.json`.
- `montar-paginas.ts`: gera `paginas/` de um pacote extraído (árvore, `LEIA-ME.txt`, `indice.csv`, `indice.json`) e dos JSON das planilhas.
- `montar-capas.ts`: gera `capa-solicitacao.html` e `capa-rddv.html` da primeira página, já rasterizada, da capa em PDF (`00-CAPA-<código>.pdf`) de uma solicitação e de um RDDV do pacote.
- `xlsx-para-json.cs`: lê `titulos.xlsx` e `Pagamentos.xlsx` (ClosedXML) e grava o conteúdo como o Excel o mostra (texto formatado, negrito, link).
- `baixar-pagamentos.ts`: baixa o `Pagamentos.xlsx` pela rota legada `GET /api/Export/payments` com a chave de exportação.

Por que versionar as páginas: o pacote depende do estado do banco e da hora da geração; com as páginas no repositório a recaptura
(M9) não precisa de banco nem de semente. Só é preciso refazer tudo se a estrutura do pacote mudar.

## Páginas

| Página | Mostra | Foto |
|---|---|---|
| `arvore.html` | pasta do ZIP extraído (pastas SOL-/RDDV-, cada uma com a capa `00-CAPA-<código>.pdf` como primeira entrada, e a raiz) | `pacote-arvore-extraida` |
| `capa-solicitacao.html` | primeira página da capa em PDF de uma solicitação, com a seção Centro de custo, projeto e PCA marcada (`#destaque-centro-custo`) | `pacote-capa-pdf` |
| `capa-rddv.html` | primeira página da capa em PDF de um RDDV (duas páginas no PDF), com a mesma marca | `pacote-capa-rddv` |
| `planilha-solicitacoes.html` | `titulos.xlsx`, aba Solicitações (quatro abas à vista) | `pacote-planilha-abas` |
| `planilha-rddvs.html`, `planilha-despesas.html` | abas RDDVs e Despesas dos RDDVs | só vídeo |
| `planilha-anexos.html` | aba Anexos, oito colunas | `pacote-planilha-anexos` |
| `indice-csv.html` | `indice.csv` | `pacote-indice-csv` |
| `indice-json-inicio.html`, `indice-json-arquivos.html` | começo do `indice.json` (versão 3, com o campo `capa` dos dois primeiros títulos) e seção `arquivos` | só vídeo |
| `leia-me.html` | `LEIA-ME.txt` inteiro | `pacote-leia-me` |
| `pagamentos.html` | `Pagamentos.xlsx`, aba Pagamentos | `pagamentos-excel-previa` |

## Abrir uma página num spec (foto ou vídeo)

```ts
import { pathToFileURL } from "node:url";
const url = (pagina: string) =>
  pathToFileURL(new URL(`./g2-fontes/paginas/${pagina}.html`, import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1")).href;
await page.goto(url("planilha-anexos"));   // spec em e2e/manual/; num spec em e2e/manual/video/ use "../g2-fontes/..."
await expect(page.locator("#janela")).toBeVisible();
```

## Refazer as páginas

Da raiz do repositório, com a stack local de pé e `PAGUEARES_SEMENTE_SENHA` na sessão (nada é impresso):

1. Gerar o pacote: `node tools/exportacao/medir/medir.ts --login fin.semente@exemplo.invalid --filtro '{"tipoTitulo":0,"dataSolicitacaoInicio":"2025-11-09","dataSolicitacaoFim":"2025-11-13"}' --zip pacote.zip --saida medicao.json`
   (a janela de datas escolhida traz 5 solicitações e 1 RDDV com despesas, todos com anexos, e um nome de anexo repetido que ganha o sufixo "(2)").
2. Extrair o ZIP numa pasta vazia (fora do repositório).
3. Planilhas: `dotnet run e2e-docs/e2e/manual/g2-fontes/xlsx-para-json.cs -- <pasta>/titulos.xlsx dados/titulos.json`; e
   `node e2e-docs/e2e/manual/g2-fontes/baixar-pagamentos.ts Pagamentos.xlsx 2025-11-09 2025-11-13` seguido do mesmo `xlsx-para-json.cs` para `dados/pagamentos.json`.
4. `node e2e-docs/e2e/manual/g2-fontes/montar-paginas.ts --pacote <pasta extraída> --dados dados --saida e2e-docs/e2e/manual/g2-fontes/paginas`.
5. Capas: rasterizar a primeira página da capa de uma solicitação e de um RDDV do pacote extraído, com poppler num contêiner (nada
   de Python; a imagem `debian:stable-slim` serve) e, na mesma passada, pedir as caixas das palavras, de onde sai a posição da
   seção Centro de custo, projeto e PCA. Com `<pacote>` e `<raster>` (pasta vazia) em caminhos do Windows:
   ```
   docker run --rm -v <pacote>:/pacote:ro -v <raster>:/saida debian:stable-slim sh -c 'apt-get update -qq && apt-get install -y -qq poppler-utils && \n     pdftoppm -r 110 -png -f 1 -l 1 /pacote/SOL-001127/00-CAPA-SOL-001127.pdf /saida/sol && pdftoppm -r 110 -png -f 1 -l 1 /pacote/RDDV-000785/00-CAPA-RDDV-000785.pdf /saida/rddv && \n     pdftotext -bbox -f 1 -l 1 /pacote/SOL-001127/00-CAPA-SOL-001127.pdf /saida/sol-bbox.html && pdftotext -bbox -f 1 -l 1 /pacote/RDDV-000785/00-CAPA-RDDV-000785.pdf /saida/rddv-bbox.html'
   node e2e-docs/e2e/manual/g2-fontes/montar-capas.ts --raster <raster> --saida e2e-docs/e2e/manual/g2-fontes/paginas --sol SOL-001127 --rddv RDDV-000785
   ```
   (troque os códigos pelos de uma solicitação e de um RDDV do pacote que gerou). Os PNG e os PDF ficam fora do repositório; só o
   HTML das capas é versionado.
6. Conferir o pacote com `dotnet run tools/exportacao/verificar/verificar.cs -- pacote.zip` (deve sair APROVADO).
