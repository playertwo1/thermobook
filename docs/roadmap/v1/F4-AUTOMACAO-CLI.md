# F4 — Automação inteligente e CLI JSON

**Estado:** Não iniciada. **Checkpoint:** CP4. **Índice:** [V1](../V1.md).

**Resultado:** As regras do modo automático permitem reordenação de prioridade e prévia em tempo real, os ajustes de tela/brilho têm restauração garantida e a `thermobook-cli` expõe o estado completo em JSON para automação externa.

**Pré-requisito:** CP3 aprovado.

## Subfases

- [ ] **F4.1** Adicionar reordenação de prioridade (subir/descer) na lista de regras por programa em Configurações e uma linha de prévia ("Modo que valeria agora: X — motivo"), totalmente operável por teclado.
- [ ] **F4.2** Revisar e endurecer a sincronia de taxa de atualização (Hz) e brilho por modo de energia com fallback seguro e restauração garantida ao trocar de modo ou encerrar o app (D4).
- [ ] **F4.3** Expandir `thermobook-cli` com `status --json` (temperatura, CPU, GPU, RAM, bateria, rede, modo ativo, segundo plano e regra automática ativa) e subcomando para exportar diagnóstico, documentando o schema no `README.md`.
- [ ] **F4.4** Cobrir com testes unitários a reordenação/prévia de regras, o contrato JSON da CLI e o rollback de taxa de atualização/brilho.

## Aceite (CP4)

- `thermobook-cli status --json` retorna JSON válido e documentado em < 100 ms quando o app está rodando (e código de saída claro quando não está).
- Reordenação e prévia de regras funcionam apenas com teclado e refletem exatamente a decisão de `AutoMode.Decide`.
- Trocar de modo e sair do app restaura taxa de atualização e brilho sem deixar estado órfão.
- Build, formatação e testes verdes no CI Windows.
