<p align="center">
  <img src="docs/img/banner.png" alt="ThermoBook: ícone de termômetro, nome do app e a pílula horizontal com 54°, CPU 12, GPU 3, RAM 61 e disco 8">
</p>

<p align="center">
  <a href="https://github.com/playertwo1/thermobook/releases"><img alt="Última versão" src="https://img.shields.io/github/v/release/playertwo1/thermobook?include_prereleases&label=vers%C3%A3o"></a>
  <a href="https://github.com/playertwo1/thermobook/actions/workflows/build.yml"><img alt="Build da main" src="https://github.com/playertwo1/thermobook/actions/workflows/build.yml/badge.svg?branch=main"></a>
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-0078D4">
</p>

<p align="center">
  <a href="#instalar">Instalar</a> ·
  <a href="#como-usar">Como usar</a> ·
  <a href="#linha-de-comando">Linha de comando</a> ·
  <a href="#como-funciona">Como funciona</a> ·
  <a href="#compilar">Compilar</a> ·
  <a href="docs/ROADMAP.md">Roadmap</a>
</p>

**ThermoBook** é uma pílula flutuante para Windows que mostra **temperatura, CPU, GPU, RAM e disco** o tempo todo, presa à borda da tela, e troca o **modo de energia** do processador com um clique. Feito para notebooks finos que esquentam: no notebook de testes (Samsung Galaxy Book6 Pro), o modo **Frio** baixou a temperatura sob carga de **83–86 °C para 54–57 °C**.

Ele substitui uma pasta de scripts `.bat`/`.ps1` (modos de energia, tampa fechada sem suspender, desligar a tela, limpeza, otimização) por um app só, **sem rodar como administrador** e **sem driver de kernel**.

> **Versão atual:** em [Releases](https://github.com/playertwo1/thermobook/releases), com as mudanças de cada uma no [CHANGELOG](CHANGELOG.md).

## Sumário

- [O que faz](#o-que-faz)
- [Instalar](#instalar)
- [Como usar](#como-usar)
- [Linha de comando](#linha-de-comando)
- [Como funciona](#como-funciona)
- [Limites conhecidos](#limites-conhecidos)
- [Compilar](#compilar)
- [Organização do repositório](#organização-do-repositório)
- [Contribuir](#contribuir)

## O que faz

| | |
|---|---|
| **Pílula** | Temperatura com cor por limiar (verde < 75 °C, laranja até 89 °C, vermelho a partir de 90 °C), anéis de CPU, GPU, RAM e disco, bateria e rede opcionais e um ponto com o modo atual. Prende em qualquer borda ou fica solta; some com app em tela cheia; não rouba o foco nem aparece no Alt+Tab. Dá para escolher os indicadores, travar a posição, ajustar a opacidade e deixar os cliques passarem. |
| **6 modos de energia** | Economia, Frio, Eficiência, Equilibrado, Alto e Máximo. Gravam turbo, limites de CPU, EPP, núcleos e disco ocioso no plano ativo. Você também pode salvar **perfis personalizados** de turbo e limite. |
| **Modo segundo plano** | Tampa fechada e inatividade não suspendem o PC, por um tempo definido ou até você desligar. Guarda os valores originais de cada plano e devolve exatamente esses ao desligar. |
| **Tela** | Desliga pelo painel rápido ou pelo atalho global. Opcionais: taxa de atualização e brilho diferentes na bateria e na tomada, e **tampa fechada automática** com monitor externo na tomada. |
| **Ferramentas** | Limpeza de temporários, cache do Windows Update e DNS; otimização do Windows em itens marcáveis (privacidade, desempenho, TRIM, apps pré-instalados) com **Desfazer**. Só o que é de máquina pede UAC, na hora do clique. |
| **Alertas** | Avisa quando a temperatura da CPU passa do limite por um tempo, com opção de trocar sozinho para o modo Frio. Opcionais: GPU NVIDIA, RAM e bateria baixa. |
| **Modo automático** | Troca de modo por bateria ou tomada, programa aberto (ex.: `ffmpeg` → Frio), tela cheia, monitor externo, sessão bloqueada, inatividade ou horário. Só age quando a condição muda; o calor continua mandando. |
| **Limpeza agendada** | Semanal ou mensal, pelo Agendador de Tarefas, só na tomada. Pede UAC uma vez ao agendar; o app do dia a dia segue sem administrador. |
| **Histórico** | Uma linha por minuto em CSV (`%AppData%\ThermoBook\historico`, 30 dias, abre no Excel) e gráfico de 24 h na aba Monitor. |
| **Rede** | Download e upload em tempo real nos detalhes e na aba Monitor, com adaptador automático ou fixo. Só lê enquanto alguma tela mostra. |
| **GPU NVIDIA** | Temperatura da placa nos detalhes, no painel e no CSV, lida pela NVML do driver (sem driver nenhum a mais). A pílula segue na CPU. |
| **Atualização** | Avisa de versão nova na Release, confere o SHA-256 e instala em silêncio com um clique. Dá para desligar; não envia dado seu. |
| **Diagnóstico e backup** | Relatório e log locais para copiar ou exportar, e exportação e importação das configurações. Nada é enviado. |

<p align="center">
  <img src="docs/img/pilula.png" width="600" alt="Pílula vertical presa à borda direita e horizontal presa ao topo, saindo da borda em curva, com 54°, anéis de CPU 12, GPU 3, RAM 61 e disco 8 e o ponto azul do modo Frio com anel de segundo plano">
</p>

## Instalar

1. Baixe o `ThermoBook-Setup-<versão>.exe` em [Releases](https://github.com/playertwo1/thermobook/releases).
2. Rode o instalador. Ele instala **só para o seu usuário**, sem pedir administrador, e já traz o .NET embutido.
3. O Windows SmartScreen pode avisar "Editor desconhecido" (o instalador não é assinado): **Mais informações → Executar assim mesmo**.

Para conferir o arquivo antes de rodar, compare o resultado com o `SHA256SUMS.txt` da mesma Release (PowerShell, na pasta do download):

```powershell
Get-FileHash .\ThermoBook-Setup-*.exe -Algorithm SHA256
```

**Atualizar:** rode o instalador novo por cima ou use o aviso de atualização do app; as configurações são mantidas. A partir da 0.12.2 o instalador fecha e reabre o app sozinho. **Se você está na 0.12.1 ou anterior, saia do app antes** (botão direito na pílula → Sair).

**Requisitos:** Windows 10 versão 2004 ou mais novo, x64. Feito e testado no Windows 11.

**Desinstalar** (Configurações → Apps) desliga o modo segundo plano, desfaz os ajustes da otimização (os de máquina pedem UAC), volta o processador ao modo Eficiência e remove o "Iniciar com o Windows". No fim, pergunta se você quer apagar também as configurações e o histórico; o padrão é manter.

## Como usar

| Ação | Onde |
|---|---|
| Ver os detalhes (zonas de temperatura, GHz, turbo, RAM em GB, apps que mais usam CPU, RAM e disco) | Passar o mouse na pílula |
| Trocar modo, segundo plano, desligar a tela | Clicar na pílula (painel rápido, funciona só com teclado) |
| Mover a pílula | Arrastar até uma borda (ela assume a forma antes de soltar) ou deixar solta no meio |
| Menu completo | Botão direito na pílula ou no ícone da bandeja |
| Gráficos, modos com descrição, ferramentas, configurações | **Abrir painel completo**, no painel rápido |

Atalhos globais, que você pode trocar em Configurações → Atalhos:

| Atalho | Ação |
|---|---|
| `Ctrl+Alt+Shift+P` | Abrir o painel rápido |
| `Ctrl+Alt+Shift+M` | Passar para o próximo modo |
| `Ctrl+Alt+Shift+D` | Desligar a tela |

Há outros opcionais, vazios por padrão, para a pílula, o segundo plano e cada modo.

<table>
  <tr>
    <td><img src="docs/img/flyout.png" alt="Detalhes que crescem da pílula: 54°, temperatura por zona, modo Frio, barras de CPU (2,10 GHz), GPU, RAM (9,1 de 14,9 GB) e disco e segundo plano ligado"></td>
    <td><img src="docs/img/painel-rapido.png" alt="Painel rápido com os 6 modos (Frio selecionado), botões Segundo plano ligado, Desligar tela e Ferramentas, Tela: 120 Hz e Abrir painel completo"></td>
  </tr>
  <tr>
    <td align="center">Passar o mouse: detalhes</td>
    <td align="center">Clicar: painel rápido</td>
  </tr>
</table>

<p align="center">
  <img src="docs/img/painel-monitor.png" alt="Painel completo, aba Monitor: botões Ao vivo e 24 h e cartões de temperatura, processador, GPU, memória RAM, disco, bateria e rede, cada um com gráfico, mínimo e máximo">
  <br><sub>Painel completo, aba Monitor</sub>
</p>

<details>
<summary>Abas Modos, Ferramentas e Configurações</summary>

**Modos**

<img src="docs/img/painel-modos.png" alt="Aba Modos: os 6 modos com descrição, Frio selecionado, ações diárias e controles avançados de turbo, limite da CPU e nome do perfil personalizado">

**Ferramentas**

<img src="docs/img/painel-ferramentas.png" alt="Aba Ferramentas: limpeza com a opção da Lixeira desmarcada, limpeza automática e itens de otimização do Windows">

**Configurações**

<img src="docs/img/painel-configuracoes.png" alt="Aba Configurações: seções Pílula, Atalhos, Alertas, Automático e Sistema, com indicadores, trava, cliques e opacidade da pílula">

</details>

As imagens são o desenho real das janelas do app, geradas com dados de exemplo.

### Os modos

| Modo | Para quê | Turbo | CPU máx. |
|---|---|---|---|
| Economia | Bateria e silêncio | desligado | 70% |
| Frio | Dia a dia sem esquentar | desligado | 100% |
| Eficiência | Padrão de fábrica do notebook | eficiência | 100% |
| Equilibrado | Equilíbrio entre desempenho e temperatura | ligado | 100% |
| Alto | Mais desempenho | agressivo | 100% |
| Máximo | Tudo no máximo | agressivo | 100% |

Valores completos (CPU mínima, EPP, núcleos, disco) no [ROADMAP 7.2](docs/archive/ROADMAP-v0.2.md#72-catálogo-de-modos). Se o modo for trocado por fora (Configurações do Windows), o app mostra **Personalizado**; se o plano de energia mudar, ele reaplica o modo salvo.

## Linha de comando

O instalador traz a `thermobook-cli`, que controla o ThermoBook **já aberto**, sem administrador. Marque "Adicionar thermobook-cli ao PATH" na instalação ou chame pela pasta do app:

```powershell
& "$env:LOCALAPPDATA\Programs\ThermoBook\thermobook-cli.exe" status
```

| Comando | O que faz |
|---|---|
| `status` | Modo atual, segundo plano e taxa da tela |
| `mode list` · `mode get` · `mode set Frio` | Lista, mostra e troca o modo |
| `background on --minutes 90` · `background on --indefinite` | Liga o segundo plano por um tempo ou sem prazo (`--keep-screen-on` mantém a tela ligada) |
| `background extend --minutes 30` · `background status` · `background off` | Estende, consulta e desliga |
| `refresh get` · `refresh toggle` · `refresh set 120` | Lê, alterna e define a taxa da tela em Hz |
| `display off` | Desliga a tela |

Todos aceitam `--json`, para scripts. Códigos de saída: `0` sucesso, `2` argumento inválido, `3` app fechado, `4` comando falhou, `5` tempo esgotado.

O próprio app aceita dois argumentos:

```powershell
& .\ThermoBook.exe --diagnostico | Out-String   # sensores e valores do plano x esperados
.\ThermoBook.exe --bandeja                      # abre só na bandeja, sem o painel
```

## Como funciona

```mermaid
flowchart LR
    subgraph app["ThermoBook.exe (usuário comum)"]
        S["SensorService<br/>thread de fundo, WMI"] -->|Snapshot a cada 1 s| T["TrayApp<br/>estado único (ModeStore)"]
        T --> P["Pílula"]
        T --> F["Detalhes"]
        T --> Q["Painel rápido"]
        T --> M["Painel completo"]
        T --> I["Ícone da bandeja"]
        T -->|modos, segundo plano| PW["PowerService<br/>powrprof.dll"]
        T -->|ajustes da conta| R["Registro HKCU"]
    end
    C["thermobook-cli.exe"] -->|comandos locais| T
    T -->|"--tarefa (UAC)"| E["ThermoBook.exe elevado<br/>lista fechada de tarefas"]
    E -->|relatório JSON| T
    E --> X["Limpeza, TRIM,<br/>Delivery Optimization"]
```

- **Sensores** só na thread de fundo; a interface lê o último `Snapshot`. Temperatura vem das zonas térmicas ACPI (WMI), sem driver.
- **Energia** pela API do Windows (`powrprof.dll`), nunca chamando `powercfg.exe`. Os modos são gravados no plano ativo, não num GUID fixo.
- **Um só estado**: bandeja, pílula, painel rápido e painel completo recebem a mudança por evento e atualizam juntos.
- **Administrador só num processo separado**: o app relança a si mesmo com `--tarefa <nome>`; o processo elevado aceita só nomes de uma lista fechada, faz a tarefa, grava um relatório e sai.
- **Tudo reversível**: o valor anterior é guardado antes de gravar (`%AppData%\ThermoBook\settings.json` para o que é da conta; `HKLM\SOFTWARE\ThermoBook` para o que é de máquina). O que não tem volta (esvaziar a Lixeira, remover apps) fica desmarcado e pede confirmação.

Decisões e o porquê de cada uma em [docs/STATE.md](docs/STATE.md#decisões-tomadas); visual em [DESIGN.md](DESIGN.md).

## Limites conhecidos

- **Temperatura da GPU** integrada (Intel Arc) não é exposta sem driver: a pílula mostra só o uso.
- **Temperatura da CPU** vem das zonas ACPI, não do sensor por núcleo.
- **Overlay do modo de energia do Windows** só pega com o plano Equilibrado ativo; fora dele os valores do processador valem mesmo assim.
- **Ventoinha** é do firmware Samsung; o app só abre o app de configurações Samsung quando ele existe.
- **Instalador sem assinatura** (SmartScreen) e `.exe` de ~135 MB (.NET embutido e o SDK do Windows para remover apps).

Lista completa em [PRODUCT.md](PRODUCT.md#limites-conhecidos).

## Compilar

Precisa do [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) no Windows.

```
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/ThermoBook
```

Instalador (precisa do Inno Setup 6: `winget install JRSoftware.InnoSetup`):

```
dotnet publish src/ThermoBook -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:Version=0.12.2 -o publish
dotnet publish src/ThermoBook.Cli -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:Version=0.12.2 -o publish
ISCC installer\ThermoBook.iss /DMyAppVersion=0.12.2
```

O instalador sai em `installer\Output\`. Para publicar, atualize o `CHANGELOG.md` e envie uma tag `vX.Y.Z`: o `.github/workflows/release.yml` gera o instalador, o `SHA256SUMS.txt` e a release.

## Organização do repositório

| Caminho | O quê |
|---|---|
| [`src/ThermoBook/`](src/ThermoBook) | App WinForms: bandeja (`TrayApp`), pílula (`PillForm`, `PillLayout`, `PillDock`), detalhes (`Flyout`), painel rápido e painel completo |
| [`src/ThermoBook.Cli/`](src/ThermoBook.Cli) | `thermobook-cli`, a linha de comando |
| [`src/ThermoBook/Services/`](src/ThermoBook/Services) | Sensores, energia, segundo plano, atalho, limpeza, otimização, tarefas elevadas, desinstalação |
| [`tests/ThermoBook.Tests/`](tests/ThermoBook.Tests) | Testes xUnit (lógica de encaixe, modos, snapshot do segundo plano, parser das tarefas, registro com chave falsa) |
| [`installer/`](installer) | Script do Inno Setup |
| [`docs/`](docs) | [Roadmap](docs/ROADMAP.md), [estado atual](docs/STATE.md), [mapa de arquivos](docs/INDEX.md), [checklist de verificação](docs/VERIFICACAO.md) |
| [`prototype/` (tag `v0.4.1`)](https://github.com/playertwo1/thermobook/blob/v0.4.1/prototype/Monitor_Temperatura.ps1) | Protótipo original em PowerShell (arquivado no histórico Git) |

## Contribuir

O trabalho segue o [ROADMAP](docs/ROADMAP.md), uma subfase por vez, com teste para toda lógica nova e interface em português do Brasil. Regras de arquitetura (sem administrador no app principal, sem driver, sem `powercfg`/PowerShell por processo, toda mudança reversível) estão no [AGENTS.md](AGENTS.md), que vale para pessoas e agentes de código.
