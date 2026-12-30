# F1 — Release v0.13.0 e validação real

**Estado:** Não iniciada. **Checkpoint:** CP1. **Índice:** [V1](../V1.md).

**Resultado:** Os últimos ajustes pendentes do #146 estão na `main`, a **v0.13.0** está publicada com instalador/SHA-256 conferidos e foi validada no notebook via atualização pelo próprio app (painel modernizado, rede e CPU em repouso).

**Pré-requisito:** Nenhum (#144 e #158 já estão na `main`).

## Subfases

- [ ] **F1.1** Trazer os 3 ajustes pequenos aproveitáveis do #146 num PR focado: atalho "Diagnóstico" na barra de salto das Configurações, aviso ao desmarcar o último dia da agenda e registro de erros no log, com testes unitários.
- [ ] **F1.2** Abrir PR de bump para a **v0.13.0** (`CHANGELOG.md`, `README.md`, `docs/STATE.md` e versão do projeto), mesclar com CI verde, criar a tag `v0.13.0` e conferir o instalador e o SHA-256 gerados pelo `release.yml`.
- [ ] **F1.3** Validar no notebook a atualização pelo próprio app (sair da v0.12.2 instalada para a v0.13.0 pelo balão/Configurações) e confirmar que `settings.json`, posição da pílula e reinício/desligamento real do Windows funcionam sem travar.
- [ ] **F1.4** Validar no notebook a v0.13.0 em uso real: painel completo modernizado em 100%, 125% e 150% de escala, monitoramento de rede no Monitor/detalhes/pílula e CPU em repouso ≤ 1%.

## Aceite (CP1)

- Release `v0.13.0` publicada no GitHub com SHA-256 conferido e CI verde na `main`.
- Atualização v0.12.2 → v0.13.0 concluída pelo próprio ThermoBook sem perda de configurações nem intervenção manual.
- Painel modernizado e rede aprovados visualmente no notebook em 100%, 125% e 150%, com CPU em repouso ≤ 1%.
- Nenhuma regressão de foco, pílula ou fechamento silencioso pelo instalador.
