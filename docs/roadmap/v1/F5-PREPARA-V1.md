# F5 — Licença, desinstalação limpa e v1.0.0

**Estado:** Não iniciada. **Checkpoint:** CP5. **Índice:** [V1](../V1.md).

**Resultado:** O repositório tem licença definida, o ciclo completo instalar → usar → atualizar → desinstalar foi validado ponta a ponta sem resíduos no sistema e a **v1.0.0** está publicada.

**Pré-requisito:** CP4 aprovado.

## Subfases

- [ ] **F5.1** Decidir a licença com o dono (ex.: MIT, Apache-2.0 ou outra), adicionar o arquivo `LICENSE` na raiz e referenciá-lo no `README.md`.
- [ ] **F5.2** Validar o ciclo completo instalar → usar → atualizar → desinstalar em conta limpa (ou VM), conferindo que `powercfg /qh`, registro (`HKCU`/`HKLM`) e Agendador de Tarefas ficam exatamente como antes.
- [ ] **F5.3** Revisar `docs/INDEX.md`, `PRODUCT.md`, `DESIGN.md` e capturas em `docs/img/` para refletir 100% o estado da v1.0.0, respeitando a higiene de 500 KB por arquivo.
- [ ] **F5.4** Abrir PR da **v1.0.0**, publicar a tag com CI verde na `main`, conferir instalador + SHA-256 na GitHub Release e instalar no notebook.

## Aceite (CP5)

- `LICENSE` presente no repositório e documentada no `README.md`.
- Desinstalação limpa comprovada sem tarefas órfãs no Agendador, chaves pendentes de otimização ou plano de energia alterado.
- Release `v1.0.0` publicada no GitHub com SHA-256 conferido e zero pendências críticas em `docs/STATE.md`.
