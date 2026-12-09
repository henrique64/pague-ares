// Monta as páginas HTML da primeira página da capa em PDF (00-CAPA-<código>.pdf) de uma solicitação e de um RDDV.
//
// A capa não é tela do app: é um PDF do pacote REAL. O PDF é rasterizado fora do repositório (poppler, receita no README
// desta pasta) e a página guarda só a imagem da primeira página embutida em base64, dentro de uma moldura de leitor de
// PDF desenhada aqui. Nada é inventado: a imagem é o que o PDF mostra. O que a página acrescenta é uma área invisível
// (`#destaque-centro-custo`) sobre a seção "Centro de custo, projeto e PCA", para o spec colocar o contorno de destaque;
// a posição vem das coordenadas das palavras que o `pdftotext -bbox` informa, não de medida à mão.
//
// Uso:  node montar-capas.ts --raster <pasta> --saida <pasta> --sol <SOL-nnnnnn> --rddv <RDDV-nnnnnn>
// A pasta --raster tem os arquivos que o README manda gerar: sol-1.png, rddv-1.png, sol-bbox.html e rddv-bbox.html.
import { readFileSync, writeFileSync, mkdirSync } from "node:fs";
import { join } from "node:path";

const args = process.argv.slice(2);
const opcao = (nome: string): string => {
  const i = args.indexOf(nome);
  if (i < 0 || i + 1 >= args.length) throw new Error(`Falta ${nome}. Uso: node montar-capas.ts --raster <pasta> --saida <pasta> --sol <código> --rddv <código>`);
  return args[i + 1];
};
const pastaRaster = opcao("--raster");
const pastaSaida = opcao("--saida");
const codigoSol = opcao("--sol");
const codigoRddv = opcao("--rddv");
mkdirSync(pastaSaida, { recursive: true });

const DPI = 110;
const PT_PARA_PX = DPI / 72;
const esc = (s: string): string => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

interface Palavra {
  texto: string;
  yMin: number;
  yMax: number;
}

function palavrasDe(bbox: string): { largura: number; palavras: Palavra[] } {
  const pagina = /<page width="([\d.]+)"/.exec(bbox);
  if (!pagina) throw new Error("bbox sem <page>");
  const palavras = [...bbox.matchAll(/<word xMin="[\d.]+" yMin="([\d.]+)" xMax="[\d.]+" yMax="([\d.]+)">([^<]*)<\/word>/g)].map(
    (m): Palavra => ({ yMin: Number(m[1]), yMax: Number(m[2]), texto: m[3] }),
  );
  return { largura: Number(pagina[1]), palavras };
}

/** Faixa (em px da imagem) da seção "Centro de custo, projeto e PCA": do título da seção até o fim da linha de valores. */
function faixaDoCentroDeCusto(bbox: string): { x: number; y: number; largura: number; altura: number } {
  const { largura, palavras } = palavrasDe(bbox);
  const titulo = palavras.find((p) => p.texto === "CENTRO");
  const valorDoPca = palavras.find((p) => /^PCA-\d+$/.test(p.texto));
  if (!titulo || !valorDoPca) throw new Error("A capa não tem a seção Centro de custo, projeto e PCA na primeira página");
  const margem = 36; // pt, um pouco além da margem do conteúdo (42,5 pt)
  const topo = titulo.yMin - 4;
  const fundo = valorDoPca.yMax + 6;
  return {
    x: Math.round(margem * PT_PARA_PX),
    y: Math.round(topo * PT_PARA_PX),
    largura: Math.round((largura - 2 * margem) * PT_PARA_PX),
    altura: Math.round((fundo - topo) * PT_PARA_PX),
  };
}

function pngEmBase64(arquivo: string): { base64: string; largura: number; altura: number } {
  const bytes = readFileSync(arquivo);
  if (bytes.readUInt32BE(0) !== 0x89504e47) throw new Error(`${arquivo} não é PNG`);
  return { base64: bytes.toString("base64"), largura: bytes.readUInt32BE(16), altura: bytes.readUInt32BE(20) };
}

const CSS = `
*{box-sizing:border-box}
html,body{margin:0;background:#dfe3e8;font-family:"Segoe UI",Arial,sans-serif;color:#1f2328}
body{padding:20px}
.janela{background:#fff;border:1px solid #8a8f98;box-shadow:0 2px 8px rgba(0,0,0,.25)}
.titulo{height:32px;background:#f3f4f6;border-bottom:1px solid #c9ccd1;display:flex;align-items:center;padding:0 12px;font-size:13px;color:#333}
.titulo b{font-weight:600}
.leitor{background:#525659;padding:24px 0}
.folha{position:relative;margin:0 auto;box-shadow:0 1px 6px rgba(0,0,0,.55);background:#fff;line-height:0}
.folha img{display:block}
#destaque-centro-custo{position:absolute}
`;

function paginaDaCapa(nomeDoArquivo: string, descricao: string, png: string, bbox: string): string {
  const img = pngEmBase64(join(pastaRaster, png));
  const faixa = faixaDoCentroDeCusto(readFileSync(join(pastaRaster, bbox), "utf8"));
  const larguraDaJanela = img.largura + 2 * 45;
  const corpo = `<div class="janela" id="janela" style="width:${larguraDaJanela}px"><div class="titulo"><b>${esc(nomeDoArquivo)}</b>&nbsp;&nbsp;(${esc(descricao)})</div>
<div class="leitor"><div class="folha" style="width:${img.largura}px;height:${img.altura}px"><img id="capa" width="${img.largura}" height="${img.altura}" alt="${esc(`Primeira página de ${nomeDoArquivo}`)}" src="data:image/png;base64,${img.base64}"><div id="destaque-centro-custo" style="left:${faixa.x}px;top:${faixa.y}px;width:${faixa.largura}px;height:${faixa.altura}px"></div></div></div></div>`;
  return `<!DOCTYPE html>\n<html lang="pt-BR"><head><meta charset="utf-8"><title>${esc(nomeDoArquivo)}</title><style>${CSS}</style></head><body>\n${corpo}\n</body></html>\n`;
}

writeFileSync(
  join(pastaSaida, "capa-solicitacao.html"),
  paginaDaCapa(`00-CAPA-${codigoSol}.pdf`, "primeira página da capa em PDF de uma solicitação", "sol-1.png", "sol-bbox.html"),
);
writeFileSync(
  join(pastaSaida, "capa-rddv.html"),
  paginaDaCapa(`00-CAPA-${codigoRddv}.pdf`, "primeira página da capa em PDF de um RDDV", "rddv-1.png", "rddv-bbox.html"),
);

console.log(`Páginas das capas gravadas em ${pastaSaida}`);
