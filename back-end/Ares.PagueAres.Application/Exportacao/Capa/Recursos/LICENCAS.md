# Recursos embutidos da capa em PDF

Arquivos embutidos no assembly `Ares.PagueAres.Application` (veja os `EmbeddedResource` do `.csproj`) e usados pela capa em PDF da exportação de títulos (`Exportacao/Capa`).

| Arquivo | Origem | Licença |
|---------|--------|---------|
| `Roboto-Regular.ttf` | Fonte Roboto completa (latino, grego e cirílico), peso 400, versão 2.138, do arquivo `roboto-unhinted.zip` da release oficial [googlefonts/roboto v2.138](https://github.com/googlefonts/roboto/releases/tag/v2.138). SHA-256 `f3edb8058e523f5612bfd99d0745e661568ad85e1b6217bc62f786fabae624c6` | Apache License 2.0 (`LICENSE-Roboto.txt`) |
| `Roboto-Bold.ttf` | Fonte Roboto completa, peso 700, mesma release e mesmo arquivo. SHA-256 `2ca2b3bfc2c2d43fa8f2b7227982d735fd537ecf113a4c56cc2d292bcc3106c8` | Apache License 2.0 (`LICENSE-Roboto.txt`) |
| `LICENSE-Roboto.txt` | Texto da licença que acompanha a fonte no mesmo `roboto-unhinted.zip` | — |
| `ares_report.png` | Cópia de `front-end/src/assets/img/ares_report.png` (logo do relatório imprimível) | Marca da Ares, uso interno |

A fonte não é cópia do front-end: o front usa o subconjunto latino (`roboto-v29-latin-*.ttf`), que não tem os glifos de letras como `Ł`, `ź` e `Ş` nem dos alfabetos grego e cirílico, e na capa essas letras saíam como quadrados. Mesmo a Roboto completa não cobre chinês, japonês, coreano nem emoji, que continuam saindo como quadrados.

Ao trocar o logo no front-end, atualize também a cópia daqui.
