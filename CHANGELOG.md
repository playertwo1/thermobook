# Changelog

Mudanças que afetam quem usa o ThermoBook. O histórico anterior à 0.11.0 está nas [Releases](https://github.com/playertwo1/thermobook/releases).

## [Não lançado]

### Novidades
- **Rede:** velocidade de download e upload nos detalhes da pílula e num cartão novo da aba Monitor. Na pílula ela é opcional (Configurações → Pílula → Rede).
- **Adaptador:** o padrão soma os adaptadores físicos ativos e ignora VPNs. Dá para fixar um só em Configurações → Rede; se ele for desconectado, o app mostra "indisponível" em vez de trocar por outro.

### Melhorias
- **Painel completo:** visual novo nas quatro abas, no estilo da pílula: cartões arredondados por assunto, ícone em cada métrica, chaves liga/desliga e botões mais claros sobre os cartões.
- **Janela pequena:** no tamanho mínimo, os rótulos dos limites de temperatura não ficam mais um sobre o outro, e o texto do disco termina com reticências em vez de ser cortado.

### Validação
- Num notebook, a velocidade medida num download de cerca de 38 MB/s bateu com os contadores do Windows.

## [0.12.2] - 2026-12-30

### Correções
- **Instalador:** com o ThermoBook aberto, o instalador agora consegue fechá-lo. Antes o app ficava preso, sem a pílula, e a instalação silenciosa era cancelada. Para sair da 0.12.1 ou anterior rodando o instalador, feche o app antes: o defeito está na versão instalada.
- **Desligar o Windows:** o app passa a encerrar pelo mesmo caminho do "Sair", que grava o histórico e desfaz os modos automáticos de segundo plano e tampa fechada.

### Validação
- Testes automatizados verdes no Windows (CI). Num notebook, o app fechou em 0,1 s quando o Windows pediu, do mesmo jeito que o instalador faz. Um desligamento real do Windows ainda não foi conferido.

## [0.12.1] - 2026-12-30

### Correções
- **Painel rápido:** os cantos de fora agora têm curvas lisas, como a pílula e os detalhes.
- **Foco:** a pílula, os detalhes e o aviso de modo não tiram mais o foco do app em uso na primeira vez que aparecem.

### Validação
- Testes automatizados verdes no Windows (CI), com prints do painel e medição da abertura. Uso em um PC real ainda não foi conferido.

## [0.12.0] - 2026-12-30

Inclui também as mudanças da 0.11.0, que não teve instalador próprio.

### Novidades
- **Pílula redesenhada:** presa ao topo, à base ou às laterais, ela sai da borda da tela em curva. Cada métrica ganhou anel de uso e ícone, e a temperatura alta aparece num selo vermelho.
- **Uma forma só:** ao passar o mouse a pílula cresce e mostra os detalhes; ao clicar, vira o painel rápido. As animações respeitam os efeitos de animação do Windows.

### Melhorias
- **Arraste:** a pílula assume a forma da borda enquanto você arrasta, antes de soltar.
- **Painel rápido:** botões maiores com ícones e a temperatura atual no cabeçalho.

### Validação
- Testes automatizados verdes no Windows (CI). Aparência das curvas, fluidez das animações, escala de 200%, troca de monitor e uso de CPU em um PC real ainda não foram conferidos.

## [0.11.0] - 2026-12-30

### Novidades
- **Avisos com ação:** clicar no aviso aplica o modo Frio (GPU quente com turbo ligado) ou Economia (bateria baixa), ou abre o Monitor. (#143)
- **Erros visíveis:** aviso persistente na janela principal, com "Tentar novamente", detalhes e cópia. (#143)
- **Diagnóstico e logs:** log local com rotação e seção em Configurações para copiar ou exportar o relatório. Nada é enviado. (#145)

### Melhorias
- **Alertas:** uma única duração vale para CPU, GPU, RAM e bateria. (#143)
- **Configurações:** barra de salto entre seções, atalhos opcionais recolhidos e destaque da opacidade escolhida. (#141)
- **Modo automático:** controles de inatividade e de horário só ficam ativos com um modo escolhido, com aviso na hora se o horário for inválido. (#142)

### Validação
- Testes automatizados verdes no Windows (CI). Instalação e uso em um PC real não foram testados.
