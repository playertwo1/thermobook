---
name: ThermoBook
description: Pílula AMOLED flutuante com temperatura, CPU, GPU e RAM, painel rápido de modos e painel completo.
colors:
  background: "#000000"
  raised: "#141414"
  border: "#242424"
  track: "#242424"
  foreground: "#F4F4F6"
  muted: "#A9ABB5"
  accent: "#409CFF"
  temp-ok: "#5AD278"
  temp-warm: "#FFA53C"
  temp-hot: "#FF5555"
  cpu: "#409CFF"
  gpu: "#B482FF"
  ram: "#3CC8C8"
  disk: "#F0C83C"
  network: "#F078C8"
typography:
  family: "Segoe UI Variable, Segoe UI"
  pill-value: { size: "13px", weight: 700 }
  pill-unit: { size: "8px", weight: 400 }
  body: { size: "13px", weight: 400 }
  title: { size: "15px", weight: 600 }
  caption: { size: "11px", weight: 400 }
rounded:
  pill: "10px"
  panel: "14px"
  control: "8px"
  meter: "3px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "12px"
  lg: "16px"
---

# Design — ThermoBook

## Norte

**"O termômetro no canto."** Uma cápsula preta e discreta que se lê em meio segundo: o número da temperatura muda de cor antes de você sentir o notebook esquentar. Tudo o mais (modos, ferramentas) está a um clique, nunca na frente.

Referência de forma: a pílula de ícones do OpenUsage para Windows (cápsula preta vertical, ícones empilhados, presa à borda). O ThermoBook troca ícones de provedor por métricas.

## Cores

Fundo preto puro (AMOLED), estrutura em carvão, uma cor por métrica. As cores de temperatura são as mesmas do ícone da bandeja da v0.1 (`TrayIconRenderer.cs`), para os dois falarem a mesma língua.

| Token | Uso |
|---|---|
| `background` `#000000` | Pílula, painel rápido |
| `raised` `#141414` | Botões, segmentos, etiqueta do modo |
| `border` / `track` `#242424` | Divisórias, fundo dos medidores |
| `foreground` `#F4F4F6` | Valores |
| `muted` `#A9ABB5` | Rótulos e unidades |
| `temp-ok` `#5AD278` | Temperatura abaixo de 75 °C |
| `temp-warm` `#FFA53C` | 75 a 89 °C |
| `temp-hot` `#FF5555` | 90 °C ou mais (mesmo limite do alerta padrão) |
| `cpu` / `gpu` / `ram` | Medidor de cada métrica (mesmas cores do painel da v0.1) |
| `network` `#F078C8` | Rede: longe do verde e do vermelho da temperatura |
| `accent` `#409CFF` | Modo selecionado, foco do teclado |

Regra: vermelho e laranja só aparecem para temperatura e alertas. Uso alto de CPU não fica vermelho.

## Tipografia

Segoe UI Variable. Na pílula: temperatura 15 px negrito e valores 12,5 px semibold, sempre centralizados na mesma caixa (nada "pula" quando muda de 9 para 10). Nunca abaixo de 8 px lógicos.

## Componentes

### Forma única

Pílula, detalhes e painel rápido são a **mesma forma preta** em três tamanhos (`PillShape`). Ela sai da borda da tela e cresce; nunca aparece uma segunda caixa ao lado.

- **Presa a uma borda:** o lado da tela é reto, com uma curva côncava de 12 px em cada ponta ("orelhas"), e os cantos de dentro têm raio de 17 px (22 px quando aberta). Sem contorno.
- **Solta:** cápsula completa, com contorno de 1 px em `border`.
- Topo e base usam a pílula horizontal; as laterais, a vertical. No canto vale a borda da orientação atual.
- Curvas lisas por transparência por pixel (`UpdateLayeredWindow`). O painel rápido tem botões de verdade e usa `Region`; as curvas dele vêm de uma janela só desenhada logo atrás (`ShapeBackdrop`), com o recorte 2 px para dentro. O arredondamento e o contorno claro do DWM do Windows 11 ficam desligados.

### Pílula (estado padrão)

![Pílula vertical presa à borda direita e horizontal presa ao topo](docs/img/pilula.png)

```
 topo: ──╮ 54°  (◔) 12  (◔) 3  (◕) 61  (◔) 8  ● ╭──      lateral:  54°
          ╰──────────────────────────────────────╯                 (◔)
                                                                    12  …
```

- **Horizontal** com 34 px de altura; **vertical** com 48 px de largura.
- Temperatura primeiro, na cor do limiar. **Quente demais** vira um selo vermelho com número preto.
- Cada métrica: anel de uso (22 px na horizontal, 24 px na vertical) na cor da métrica, com um ícone de traço dentro, e o número ao lado ou embaixo.
- Indicador de modo: ponto de 8 px na cor do modo (Economia verde, Frio azul, Eficiência ciano, Equilibrado branco, Alto e Máximo roxo, Personalizado cinza; nunca vermelho ou laranja); quando o **modo segundo plano** está ligado, ganha um anel ao redor (lembrete de que a tampa não suspende).

- **Rede** (opcional, desligada por padrão): sem anel, porque não há um máximo; duas linhas com seta desenhada, download em `network` e upload em `foreground`.
- Valores indisponíveis mostram `–`, nunca `0`.

### Detalhes (passar o mouse)

Após 300 ms a própria pílula cresce, na mesma borda, para um cartão de 348 px: temperatura em 36 px com o estado por extenso e as zonas, modo atual, uma linha por métrica (ícone, nome, barra, porcentagem e complemento: GHz e turbo, vídeo e temperatura da GPU NVIDIA, RAM em GB, bateria) e, embaixo, modo automático, apps que mais usam CPU/RAM/disco, segundo plano, tampa e erro de sensor. Encolhe de volta 150 ms depois de o mouse sair. Clicar ou arrastar os detalhes vale como clicar ou arrastar a pílula.

### Painel rápido (clique)

A mesma forma, de 328 a 380 px, fundo `background`. Cabeçalho "Modo de energia" com a temperatura à direita; botões com raio de 12 px e 8 px entre eles.

1. **Modos**: grade 3×2 de 6 botões com o nome (Economia, Frio, Eficiência, Equilibrado, Alto, Máximo), sem ícone, 48 px de altura. Selecionado em `accent` com texto preto. Passar o mouse mostra a descrição.
2. **Ações**: três botões de 70 px com ícone e texto, lado a lado — *Segundo plano* (alternância, escreve "ligado"/"desligado"), *Desligar tela*, *Ferramentas* (abre o painel completo na aba Ferramentas).
3. Rodapé: "Abrir painel completo" (as configurações ficam na aba do painel completo; não há engrenagem).

Fecha com Esc, clique fora ou novo clique na pílula.

### Menu do botão direito

O mesmo menu da bandeja (um só `ContextMenuStrip` para os dois): status, Abrir painel, os 6 modos, Modo segundo plano, Desligar a tela, Ferramentas..., Mostrar pílula, Ventoinha, Iniciar com o Windows, Sair. Não há "Fixar posição".

### Painel completo

O painel da v0.1 (cartões + gráficos) ganha abas: **Monitor**, **Modos**, **Ferramentas**, **Configurações**. Mesmo fundo preto da pílula (`#000000`); cartões e botões em `raised`.

- **Forma** (`PanelShape`): cantos arredondados em três raios, 14 px no cartão, 10 px na faixa de segmentos e 8 px em botões e campos. Sem contorno em repouso; o foco do teclado desenha um anel.
- **Cartão por seção** (`SectionList`): em Modos, Ferramentas e Configurações cada título abre um cartão `raised`, com espaço preto entre eles. Botões e listas sobre o cartão sobem para `border`, senão sumiriam no fundo.
- **Escolha única** (Ao vivo / 24 h, seções das Configurações): faixa de segmentos com a opção ativa em `accent` (`SegmentBar`).
- **Chave ou caixa** (`ToggleCheck`): chave liga/desliga para uma opção que vale na hora; caixa com visto para escolher itens de uma lista ou o que uma ação vai fazer. A posição do botão e o visto mostram o estado sem depender da cor.

- Abas no jeito do OpenUsage: faixa de botões de segmento no topo, sem fundo; a aba ativa ganha fundo `raised` e negrito. Ctrl+Tab / Ctrl+Shift+Tab trocam de aba. Embaixo, o rodapé com a hora da última leitura em `muted`.
- **Monitor**: cartões de temperatura, CPU, GPU, RAM, disco e bateria em 3×2 e, embaixo, **Rede** em uma linha baixa e larga, com os valores à esquerda e o gráfico à direita. O eixo da rede se ajusta ao pico. Cada cartão leva o ícone de traço da métrica, na cor dela, e o nome em caixa normal. Em gráfico baixo os rótulos do eixo somem antes de se sobrepor.
- **Modos**: os 6 modos, um por linha, com a descrição ao lado; o atual em `accent`. Embaixo, "Avançado" (turbo e limite à mão, vira "Personalizado") e o botão da ventoinha Samsung quando o app existe.
- **Ferramentas**: limpeza (Lixeira desmarcada, pede confirmação) e otimização do Windows (Aplicar ajustes, Desfazer ajustes, status do Defender no fim).
- **Configurações**: pílula, atalho para desligar a tela, alerta (°C, segundos, trocar para Frio) e iniciar com o Windows. Salva na hora.

## Comportamento

- **Arrastar** pela pílula inteira: com o cursor a até 56 px de uma borda ela já assume a forma presa; longe das bordas, fica solta na horizontal. Posição salva por monitor (identificado pelo nome do dispositivo + resolução).
- **Nunca rouba o foco**: a pílula não ativa a janela ao ser clicada (`WS_EX_NOACTIVATE`), não aparece na barra de tarefas nem no Alt+Tab (`WS_EX_TOOLWINDOW`).
- **Sempre visível**, exceto quando um app está em tela cheia (jogo, vídeo, apresentação): a pílula se esconde e volta sozinha.
- **Atualização**: a cada segundo, sem piscar (double buffer, só redesenha se algum valor mudou).
- **Animações** (`Motion`): abrir 260 ms, fechar e trocar de borda 200 ms, saída rápida e chegada suave; o conteúdo esmaece junto, sem caixa preta vazia. O anel anima 240 ms só em saltos de 5 pontos ou mais. Tudo muda direto quando os efeitos de animação do Windows estão desligados ou em Área de Trabalho Remota.
- **DPI**: PerMonitorV2; tamanhos acima são lógicos e escalam por monitor.

## Acessibilidade

- Cada linha da pílula tem nome acessível ("Temperatura 54 graus", "CPU 12 por cento").
- Painel rápido navegável por Tab/setas; Enter aplica; Esc fecha. Foco visível em `accent`.
- Contraste do texto `foreground` sobre preto > 15:1; `muted` > 7:1.
- Cor nunca é a única pista: os detalhes escrevem "quente"/"quente demais" ao lado do número.

## Não fazer

- Gradientes, vidro/blur, sombras grandes, animações acima de 260 ms ou em repouso.
- Ícones de marca de terceiros.
- Mais de 5 linhas na pílula. Métrica nova vai para os detalhes.
