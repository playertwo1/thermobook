# Índice

Mapa do repositório. Se criar ou mover um arquivo importante, atualize aqui.

## Documentos

| Arquivo | Para quê |
|---|---|
| [AGENTS.md](../AGENTS.md) | Regras para agentes (Claude Code, Codex, Antigravity). Comece por aqui. |
| [CLAUDE.md](../CLAUDE.md) / [GEMINI.md](../GEMINI.md) | Só apontam para o AGENTS.md. |
| [PRODUCT.md](../PRODUCT.md) | O que o app é, para quem, o que entra e o que fica de fora. |
| [DESIGN.md](../DESIGN.md) | Cores, tipografia, pílula, flyout, painel rápido, comportamento. |
| [docs/ROADMAP.md](ROADMAP.md) | Índice raiz das etapas do projeto (aponta para a etapa ativa e para os arquivos arquivados). |
| [docs/roadmap/V1.md](roadmap/V1.md) | Índice da etapa v1.0 (fatias F1–F5, com um arquivo por fatia em `docs/roadmap/v1/`). |
| [docs/archive/](archive/) | ROADMAP e STATE arquivados da v0.2 (fases 0–12) e da v0.12 (fases 13–19). Tabela de valores dos 6 modos em `ROADMAP-v0.2.md`, 7.2. |
| [docs/STATE.md](STATE.md) | Onde estamos, decisões tomadas e em aberto, riscos. |
| [docs/PLANO.md](PLANO.md) | Plano e decisões da v0.1 (histórico). |
| [README.md](../README.md) | Apresentação e como gerar o instalador. |
| [docs/VERIFICACAO.md](VERIFICACAO.md) | Checklist de verificação da v0.2 no notebook (todos os "falta verificar" das fases 7–12, em ordem). |
| [docs/VERIFICACAO-v0.3.md](VERIFICACAO-v0.3.md) | Checklist das fases 13–17 (modo automático, limpeza agendada, histórico, atualização; GPU NVIDIA em outra máquina). |
| `docs/img/pilula.png` | Imagem da pílula (vertical e horizontal, 200%), usada no README e no DESIGN. Gerada pelo `OnPaint` real do `PillForm`. |
| `docs/img/banner.png`, `flyout.png`, `painel-rapido.png`, `painel-*.png` | Banner e capturas do README: desenho real das janelas (`DrawToBitmap`) com dados de exemplo, gerados por um teste temporário. Refazer quando o visual mudar. |

## Código

| Caminho | O que faz |
|---|---|
| `src/ThermoBook/Program.cs` | Entrada: instância única, `--diagnostico`, inicia o `TrayApp`. |
| `src/ThermoBook/TrayApp.cs` | Ícone da bandeja, menu, ciclo de vida, aplica perfil. Ponto central de estado. |
| `src/ThermoBook/TrayIconRenderer.cs` | Desenha a temperatura no ícone da bandeja. |
| `src/ThermoBook/MainForm.cs` | Painel completo em abas (12.1): Monitor (cartões e gráficos) e Modos; recebe Ferramentas e Configurações prontas. |
| `src/ThermoBook/SettingsPage.cs` | Fase 12.1: aba Configurações (pílula, atalho, alerta, iniciar com o Windows). |
| `src/ThermoBook/Theme.cs` | Cores do DESIGN.md e botão escuro das abas. |
| `src/ThermoBook/PanelControls.cs` | Peças do painel completo: cantos arredondados, cartões por seção, faixa de segmentos, chave/caixa e lista suspensa. |
| `src/ThermoBook/QuickPanel.cs`, `PillForm.cs`, `PillLayout.cs`, `PillDock.cs`, `Flyout.cs`, `FloatingForm.cs` | Fases 9, 10 e 19: pílula, detalhes e painel rápido. |
| `src/ThermoBook/PillShape.cs`, `Motion.cs`, `MetricIcons.cs`, `DetailModel.cs`, `PanelButton.cs`, `ShapeBackdrop.cs` | Fase 19: forma presa à borda, animações, ícones, conteúdo dos detalhes, botão e fundo liso do painel rápido. |
| `src/ThermoBook/ModeStore.cs` | Fase 10.3: único lugar do estado do modo e do segundo plano. |
| `src/ThermoBook/Services/SensorService.cs` | Coleta WMI em thread de fundo → `Snapshot`. |
| `src/ThermoBook/Services/PowerService.cs` | P/Invoke `powrprof.dll`: turbo e limite da CPU (vira genérico na fase 7). |
| `src/ThermoBook/Services/SettingsStore.cs` | `settings.json` em `%AppData%\ThermoBook`. |
| `src/ThermoBook/Services/StartupService.cs` | Run key do "Iniciar com o Windows". |
| `src/ThermoBook/Services/TempAlert.cs` | Lógica do alerta de temperatura. |
| `src/ThermoBook/Services/Cleanup.cs` | Fase 11.2: limpeza de temporários, DNS e Lixeira (processo elevado). |
| `src/ThermoBook/Services/ElevatedTask.cs` | Fase 11: relança o app com UAC (`--tarefa`), lista fechada de tarefas, relatório JSON. |
| `src/ThermoBook/Services/Tweaks.cs` | Fase 11.3: ajustes de registro com backup e Desfazer, TRIM, status do Defender, apps pré-instalados. |
| `src/ThermoBook/Services/Uninstall.cs` | Fase 12.2: o que o desinstalador desfaz (`--restaurar`): segundo plano, ajustes da otimização, modo Eficiência. |
| `src/ThermoBook/Services/AutoMode.cs` | Fase 13: regras do modo automático (tomada/bateria, programa aberto, temperatura alta) e decisão de quando trocar. |
| `src/ThermoBook/Services/CleanupSchedule.cs` | Fase 14: limpeza agendada (horário, definição da tarefa, Agendador de Tarefas por COM, `limpeza.json`). |
| `src/ThermoBook/Services/HistoryWriter.cs` | Fase 16: histórico em CSV (um minuto por linha, um arquivo por dia, 30 dias). |
| `src/ThermoBook/Services/UpdateService.cs` | Fase 17: versão e consulta à API de Releases do GitHub (só verifica). |
| `src/ThermoBook/Services/UpdateInstaller.cs` | Fase 17: baixa o instalador, confere o SHA-256 e o roda em modo silencioso. |
| `src/ThermoBook/Services/NetworkSensor.cs` | Velocidade de rede pela IP Helper API (`GetIfTable2`), só sob demanda; formatação das taxas. |
| `src/ThermoBook/Services/NvidiaSensor.cs` | Fase 15: temperatura da GPU NVIDIA pela NVML (nvml.dll do driver); nulo sem NVIDIA. |
| `src/ThermoBook/Services/ProcessSampler.cs` | Apps que mais usam CPU, RAM e disco no flyout da pílula: leitura de processos em thread de fundo só com o flyout aberto e cálculo puro (`TopAppsCalc`). |
| `src/ThermoBook/ToolsPage.cs` | Aba Ferramentas: limpeza (11.2) e otimização do Windows (11.3: itens marcáveis, Aplicar, Desfazer). |
| `tests/ThermoBook.Tests/CoreTests.cs` | Testes xUnit. |
| `installer/ThermoBook.iss` | Instalador Inno Setup. |
| `.github/workflows/build.yml` | Build e testes em push/PR. |
| `.github/workflows/hygiene.yml` | Higiene do repositório em push/PR (bloqueia arquivos > 500 KB sem allowlist e binários `.exe`/`.zip`/`.dll`/`.docx`). |
| `.github/workflows/release.yml` | Tag `v*` → instalador na GitHub Release. |
| [`prototype/Monitor_Temperatura.ps1` (tag `v0.4.1`)](https://github.com/playertwo1/thermobook/blob/v0.4.1/prototype/Monitor_Temperatura.ps1) | Protótipo original em PowerShell (arquivado no histórico Git). |

## Arquivos previstos na próxima versão

| Caminho | Fase |
|---|---|
