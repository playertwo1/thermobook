# F2 — Validação real de sistema e multi-monitor

**Estado:** Não iniciada. **Checkpoint:** CP2. **Índice:** [V1](../V1.md).

**Resultado:** Todos os fluxos de sistema que dependem do notebook real (modo automático, limpeza agendada com UAC, histórico 24 h e atualização da cópia elevada em `Program Files`) estão validados e sem bugs abertos; itens que dependem de hardware externo estão isolados com estado explícito.

**Pré-requisito:** CP1 aprovado (v0.13.0 instalada no notebook).

## Subfases

- [ ] **F2.1** Validar **Modo automático** no notebook: troca tomada ↔ bateria em até ~2 s, abertura/fechamento de programa configurado, troca manual pausando e voltando na próxima mudança de condição.
- [ ] **F2.2** Validar **Limpeza agendada** com UAC real: agendar para +2 min, confirmar execução silenciosa sem janela nem UAC, conferir `limpeza.json` na aba Ferramentas e confirmar que desagendar remove a tarefa e a cópia em `%ProgramFiles%\ThermoBook\`.
- [ ] **F2.3** Resolver a defasagem da cópia em `%ProgramFiles%\ThermoBook\` quando o app muda de versão: detectar versão diferente e oferecer reagendamento com um clique (um UAC) na aba Ferramentas, com testes unitários.
- [ ] **F2.4** Validar **Histórico 24 h** após horas de uso real: abrir o CSV no Excel PT-BR (colunas e vírgula decimal corretas), conferir gráfico de 24 h sem lacunas falsas e comportamento na virada do dia.
- [ ] **F2.5** Validar **troca de monitor com DPI diferente** (item remanescente da fase 19.1) assim que houver segundo monitor disponível; sem segundo monitor no momento, manter marcado como condicional.

## Aceite (CP2)

- Modo automático, limpeza agendada (UAC) e histórico 24 h comprovados no notebook real, com eventuais correções já mescladas na `main`.
- Cópia elevada em `%ProgramFiles%` nunca fica silenciosamente obsoleta após uma atualização do ThermoBook.
- Itens dependentes de hardware ausente (2º monitor com DPI diferente, GPU NVIDIA) documentados explicitamente em `STATE.md` sem bloquear a etapa.
