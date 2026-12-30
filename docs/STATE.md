# Estado atual

> Atualize este arquivo no mesmo commit de cada subfase concluída. Mantenha curto: o histórico antigo fica em [archive/STATE-v0.12.md](archive/STATE-v0.12.md) e [archive/STATE-v0.2.md](archive/STATE-v0.2.md).

**Atualizado em:** 2026-12-30
**Versão publicada:** v0.12.2 (instalada no notebook; SHA-256 conferido)
**Na `main` (ainda não lançado):** monitoramento de rede (#144) e painel completo modernizado no estilo da pílula (#158).
**Próxima fatia:** [F1 — Release v0.13.0 e validação real](roadmap/v1/F1-RELEASE-013.md) (índice da etapa em [roadmap/V1.md](roadmap/V1.md)).

## Progresso da etapa v1.0

| Fatia | Resultado | Checkpoint | Estado |
|---|---|---|---|
| F1 | Ajustes do #146, v0.13.0 publicada e validada via auto-update no notebook | CP1 | Não iniciada |
| F2 | Modo automático, limpeza agendada (UAC), cópia em `Program Files`, histórico 24 h e 2º monitor validados | CP2 | Não iniciada |
| F3 | Histórico CSV e gráfico de 24 h completos com rede e bateria | CP3 | Não iniciada |
| F4 | Prioridade e prévia de regras, sincronia de Hz/brilho e CLI JSON | CP4 | Não iniciada |
| F5 | Licença, desinstalação limpa e publicação da v1.0.0 | CP5 | Não iniciada |

## Decisões tomadas (resumo ativo)

D1–D18 vêm das etapas arquivadas ([STATE-v0.12.md](archive/STATE-v0.12.md)). Principais invariantes:

- **Sem admin no dia a dia (D5):** só limpeza/otimização/agendamento pedem UAC em processo separado (`--tarefa`) com lista fechada.
- **Sem driver de kernel:** sensores via WMI/IP Helper/NVML em thread de fundo; UI lê `Latest`.
- **Tudo reversível ou confirmado (D4, D6, D13):** snapshots de energia no `settings.json` e backup de máquina em `HKLM\SOFTWARE\ThermoBook\Desfazer`.
- **Forma única da pílula (D19):** pílula, detalhes e painel rápido crescem da borda com animações de até 260 ms (aprovado no notebook em 2026-12-30).
- **Monitoramento de rede e painel modernizado (D20):** rede por IP Helper API sob demanda (#144) e as 4 abas no estilo visual da pílula com `PanelControls.cs` (#158), aprovados e mesclados na `main` em 2026-12-30.

## Pendências que dependem de hardware externo ou decisão do dono

- **Licença do repositório:** ainda sem `LICENSE` (prevista em F5.1).
- **2º monitor com DPI diferente:** último item da fase 19.1, pendente de outro monitor (F2.5).
- **GPU NVIDIA (NVML):** o notebook de testes usa Intel Arc; leitura real pendente de máquina com NVIDIA.

## Riscos ativos

- **Cópia elevada em `%ProgramFiles%` (limpeza agendada):** não se atualiza sozinha quando o ThermoBook muda de versão (tratado em F2.3).
- **Instalador sem assinatura de código:** SmartScreen exibe "Editor desconhecido"; a atualização automática confia em HTTPS + SHA-256 da Release.
- **Overlay de energia do Windows:** só atua com o plano Equilibrado ativo.

## Última sessão (2026-12-30)

- Mesclados na `main`: **#144** (monitoramento de rede via IP Helper API, com leitura de adaptadores fora da UI) e **#158** (modernização das 4 abas do painel completo no estilo da pílula); **#146** fechado.
- Fases 13–19 e estado anterior arquivados em `docs/archive/ROADMAP-v0.12.md` e `docs/archive/STATE-v0.12.md`.
- Novo roadmap criado em fatias (`docs/roadmap/V1.md` e `docs/roadmap/v1/F1`–`F5`).
