# F3 — Histórico 24 h completo (rede e bateria)

**Estado:** Não iniciada. **Checkpoint:** CP3. **Índice:** [V1](../V1.md).

**Resultado:** O histórico diário em CSV grava também velocidade de rede e nível de bateria de forma retrocompatível, e a aba Monitor exibe a visão de 24 h com resumo de picos em todos os cartões suportados.

**Pré-requisito:** CP2 aprovado.

## Subfases

- [ ] **F3.1** Estender `HistoryWriter` e `HistoryReader` com colunas opcionais de rede (`rede_down_kbps`, `rede_up_kbps`) e bateria (`bateria_pct`), preservando leitura intacta de CSVs antigos sem essas colunas (D18/A6).
- [ ] **F3.2** Habilitar a série de **24 h** nos cartões de Rede e Bateria da aba Monitor, reaproveitando o `Graph` existente e respeitando lacunas (> 3 min sem amostra).
- [ ] **F3.3** Exibir resumo rápido do período no modo 24 h (temperatura máxima/média e pico de download/upload das últimas 24 h) sem poluir o cartão.
- [ ] **F3.4** Adicionar testes de retrocompatibilidade do parser CSV (arquivos antigos, novos e mistos na virada do dia) e verificar que o benchmark de leitura de 2880 linhas passa com folga no CI.

## Aceite (CP3)

- Modo 24 h da aba Monitor exibe histórico em Temperatura, CPU, GPU, RAM, Bateria e Rede.
- Arquivos CSV gerados por versões anteriores (v0.12/v0.13) abrem sem erro e sem perda de dados no gráfico de 24 h.
- Novo CSV abre diretamente no Excel em português (`;` e vírgula decimal) sem quebrar colunas.
- Build e suíte completa de testes verdes no CI Windows.
