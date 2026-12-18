# DockWin

Dock elegante estilo macOS para o Windows 10/11. Fica no pé da tela com os seus apps fixados e os que estão abertos; os ícones crescem quando o mouse passa por cima.

![Dock](docs/dock.png)

## O que faz

- **Ampliação** igual à do macOS: o ícone embaixo do mouse cresce e os vizinhos abrem espaço, sem o Dock "fugir" do cursor. Balão com o nome do app.
- **Apps fixados e abertos**: um ponto embaixo do ícone mostra que o app está aberto (o pontinho alongado é o app da frente). Apps abertos que não estão fixados aparecem depois dos fixados, com um separador entre eles.
- **Clique** num app fechado abre (o ícone pula enquanto abre). Num app aberto, traz a janela para a frente; se ele já está na frente, minimiza (uma janela) ou passa para a próxima (várias). **Shift+clique** ou **botão do meio** abre outra janela.
- **Prévia das janelas**: pare o mouse num app aberto e aparecem as miniaturas ao vivo das janelas dele, como na barra de tarefas do Windows. Parando o mouse numa miniatura, a janela aparece sozinha na tela (as outras somem até você sair), com a prévia e o Dock por cima, para passar de uma miniatura a outra. Clique numa miniatura para ir até a janela; o **X** (ou o botão do meio) fecha. Com o mouse na prévia, o Dock não se esconde.
- **Um Dock em cada tela**: com vários monitores, cada um tem o seu Dock. Com **Cada tela com os seus apps** (padrão), cada Dock mostra só os apps abertos **naquela** tela (arrastou a janela para outro monitor, o ícone muda de Dock); os fixados, o Iniciar e a Lixeira ficam no Dock da tela principal. Uma tela sem nenhum app aberto fica sem Dock. Desligando essa opção, todos os Docks ficam iguais (o botão Iniciar fica só na principal, a não ser com **Botão Iniciar › Todas as telas**).
- **Botão direito** num app: lista as janelas, Nova janela, Manter no Dock / Remover do Dock, Adicionar separador depois, Mostrar no Explorador, Fechar.
- **Arraste** um ícone (ou um separador) para mudar a ordem; arraste para cima e solte para tirar do Dock.
- **Solte** um programa, atalho, **pasta ou arquivo** no Dock e ele fica lá: clique abre (pasta no Explorador, arquivo no app padrão) e o botão direito numa pasta lista os 10 itens mais recentes dela. Solte um arquivo num app para abrir com ele; solte na **Lixeira** para apagar (vai para a Lixeira, dá para desfazer).
- **Separadores** para organizar: botão direito num espaço vazio do Dock › **Adicionar separador** (ou num item › **Adicionar separador depois**). Arraste o separador para mudar de lugar; arraste para cima (ou botão direito › Remover separador) para tirar.
- **Iniciar do DockWin** (botão Iniciar do Dock e a **tecla Windows**): abre na tela do Dock clicado (a tecla: na tela do mouse), no lugar do Iniciar do Windows, que só abre na tela principal. Painel com o mesmo vidro do NotchyWin. É só digitar para pesquisar (sem precisar de acentos; setas + Enter abrem): acha os apps também pelo nome do programa ou em inglês ("note" acha o Bloco de Notas, "calc" a Calculadora) e páginas das Configurações e do Painel de Controle ("adicionar ou remover programas", "som", "variáveis de ambiente", "wi-fi"…). Em cima, os **fixados do Iniciar do Windows** (em ordem alfabética: a ordem do Windows não dá para ler); embaixo, todos os apps instalados. Botão direito num fixado: desafixar. Para fixar, use o Iniciar do Windows (link no rodapé) ou o botão direito no Explorador › Fixar em Iniciar: o Windows não deixa outros apps fixarem. No rodapé: Iniciar do Windows, Explorador, Configurações e desligar/reiniciar/bloquear. Esc, clicar fora ou no botão de novo fecha. Os atalhos com a tecla Windows (Win+E, Win+D…) continuam iguais.
- **Lixeira** (botão direito: esvaziar; o Windows pede confirmação), só na tela principal.
- O Dock reserva a faixa dele: janelas maximizadas param acima dele. Some sozinho na tela onde um app entra em tela cheia (jogo, vídeo, F11), mesmo que você esteja usando outra tela.
- Funciona com apps comuns e da Loja (Bloco de Notas, WhatsApp, Configurações…).

## Relógio e controles

No canto direito da tela, na altura do Dock, fica uma ilha com o relógio, a rede e o volume, o botão do Gerenciador de Tarefas (e os ícones da bandeja, mais abaixo). Ela some junto com o Dock (tela cheia, ocultar automaticamente). Cada parte pode ficar oculta, só na tela principal ou em todas as telas: veja as [Preferências](#preferências).

| Central de controle | Calendário |
|---|---|
| ![Central de controle](docs/central.png) | ![Calendário](docs/calendario.png) |

- **Rede e volume** abrem a **central de controle**:
  - **Wi-Fi** e **Bluetooth** ligam e desligam com um clique. O botão direito abre a página certa das Configurações. Sem Wi-Fi, o primeiro botão mostra a rede cabeada.
  - **Não perturbe** pausa os avisos do [NotchyWin](https://github.com/jeansf/NotchyWin) (com ele aberto).
  - **Luz noturna** abre a página das Configurações.
  - **Brilho** dos monitores, pelo próprio cabo (DDC/CI): um controle só deixa todas as telas com o mesmo brilho; **Por tela** abre um controle para cada monitor. Monitor que não aceita, ou com o DDC/CI desligado no menu dele, não aparece.
  - **Volume** com mudo e troca da saída de som (clique no nome do dispositivo).
  - **Tocando agora**, com capa, voltar, tocar/pausar e avançar. Funciona com Spotify, navegadores e outros players.
- A **roda do mouse** em cima do volume aumenta e diminui o som.
- O botão do **Gerenciador de Tarefas**, à esquerda da rede e do volume, abre o Gerenciador de Tarefas do Windows.
- O **relógio** abre o calendário do mês. As setas ou a roda do mouse trocam de mês; clicar no nome do mês volta para hoje.
- O botão direito na ilha tem atalhos para as Configurações e para ocultar o relógio, a rede e som, o Gerenciador de Tarefas ou os ícones da bandeja.

### Ícones da bandeja

Com a barra de tarefas do Windows escondida, os ícones que ficavam do lado do relógio dela (Discord, Steam, OneDrive, Bluetooth…) vão para a ilha. Clique, botão direito e duplo clique funcionam como na barra do Windows: abrem o menu e as janelas de cada app.

![Ícones da bandeja](docs/bandeja.png)

- Na primeira vez, ficam à mostra os mesmos que estavam à mostra na barra do Windows. Os outros ficam no **^**.
- **Arraste os ícones** para organizar, como na barra do Windows: na ilha, muda a ordem; da ilha para a janelinha do **^** (ou em cima do ^), o ícone fica escondido; da janelinha para a ilha, fica à mostra. Parar em cima do ^ arrastando abre a janelinha.
- **Escolher ícones…** (a engrenagem no fim da janelinha do ^, ou botão direito na ilha) lista todos em ordem alfabética, com uma chave para deixar cada um à mostra.
- Enquanto o menu ou o painel que um app abriu pelo ícone estiver aberto, o Dock não se esconde.
- Ao sair do DockWin, os ícones voltam para a bandeja do Windows.

## Preferências

Clique no ícone da bandeja ou botão direito num espaço vazio do Dock › **Preferências do Dock…**

![Preferências](docs/preferencias.png)

| Opção | O que faz |
|---|---|
| Tamanho dos ícones | 32 a 96 px. Se não couber na tela, o Dock encolhe sozinho. |
| Ampliação | Liga/desliga e escolhe o tamanho máximo. |
| Animar ao abrir apps | O ícone pula enquanto o app abre. |
| Apps abertos / Lixeira | O que aparece no Dock. Pastas e arquivos: solte no Dock (e arraste para fora para tirar). |
| Prévia das janelas | Miniaturas ao vivo ao parar o mouse num app aberto. |
| Relógio / Rede e som / Gerenciador de Tarefas / Ícones da bandeja | As partes da ilha no canto direito, cada uma **Oculto**, **Tela principal** ou **Todas as telas** (esta, com "Um Dock em cada tela"). Rede e som abre a central de controle. Os ícones da bandeja só com a barra do Windows escondida (com ela à mostra, os ícones ficam nela). |
| Fixados na barra do Windows | O que você fixar na barra de tarefas do Windows ("Fixar na barra de tarefas") aparece no Dock, e sai quando desafixado lá. Tirou do Dock? Não volta enquanto continuar fixado no Windows. |
| Botão Iniciar | Oculto, só no Dock da tela principal ou em todas as telas (com "Um Dock em cada tela"); abre o Iniciar do DockWin na tela do clique. |
| Tecla Windows abre este Iniciar | A tecla Windows sozinha abre o Iniciar do DockWin (ligado por padrão). Desligado, abre o do Windows. |
| Ocultar automaticamente | O Dock some e volta quando o mouse encosta no pé da tela (ou na pílula que fica no lugar dele, com um ponto para cada app aberto naquela tela). Com o menu Iniciar aberto, o Dock aparece. |
| Só com janela maximizada | Com "Ocultar automaticamente": o Dock só some quando há uma janela maximizada na tela dele, ou encaixada pelo Windows até o pé da tela (metade da tela, quarto de baixo, layouts de encaixe). Com janelas na tela e nenhuma assim, fica à mostra; tela sem janelas (ou só com minimizadas), some como sempre. Ligado por padrão. |
| Um Dock em cada tela | Um Dock no pé de cada monitor. Desligado: um Dock só, na tela principal, com todos os apps. |
| Cada tela com os seus apps | Cada Dock mostra só os apps abertos na sua tela; os fixados ficam no Dock da tela principal. Desligado: todos os Docks iguais. |
| Esconder a barra de tarefas do Windows | O Dock fica no lugar dela. Ao sair do DockWin, a barra volta exatamente como estava. Com "Iniciar com o Windows" ligado, ela continua escondida ao desligar o PC, para não aparecer e sumir de novo na próxima entrada; volta ao sair do DockWin, ao desligar o início automático ou ao desinstalar. Sem a barra, o relógio, os controles e os ícones da bandeja ficam na ilha do DockWin; a tecla Windows continua abrindo o Iniciar. |
| Iniciar com o Windows | Liga/desliga o início automático (ligado na primeira execução). Abre logo ao entrar no Windows, sem esperar os outros apps da inicialização. Desligar em Configurações › Aplicativos › Inicialização ou no Gerenciador de Tarefas também vale. |
| Atualizar automaticamente | Procura versão nova no GitHub e instala sozinho. |

Configuração em `%AppData%\DockWin\config.json`; erros em `%AppData%\DockWin\log.txt`.

> **A barra de tarefas sumiu e o DockWin não está aberto?** Abra o DockWin de novo e desligue "Esconder a barra de tarefas do Windows" (ou só saia pelo menu): ele devolve a barra. Isso só acontece se o DockWin for fechado à força (Gerenciador de Tarefas › Finalizar tarefa).

## Instalar

Baixe o `DockWin-x.y.z-x64.msi` da [última Release](https://github.com/jeansf/DockWin/releases/latest) e abra. Instala só para o seu usuário (sem pedir administrador), cria o atalho no menu Iniciar, liga o início com o Windows e abre o app. Não precisa instalar o .NET.

### Atualização automática

Uns 20 segundos depois de abrir, e depois a cada 6 horas, o DockWin consulta a última [Release](https://github.com/jeansf/DockWin/releases) no GitHub. Se houver versão nova, ele avisa no canto da tela, baixa o MSI, confere o tamanho e o SHA-256 informados pelo GitHub e instala em silêncio. O app fecha e reabre já atualizado.

- Para checar na hora: Preferências › **Procurar agora**, ou menu da bandeja › **Procurar atualizações**.
- Só a cópia instalada pelo MSI se atualiza. Quem roda o DockWin compilado na própria máquina (`dist\`) só recebe o aviso de que há versão nova.

## Compilar

- Teste rápido: dois cliques em `COMPILAR.bat` (precisa do .NET SDK 8 ou mais novo). O programa fica em `dist\DockWin.exe`.
- Instalador: `powershell -ExecutionPolicy Bypass -File installer\build.ps1 -Version 1.0.0` gera `out\DockWin-1.0.0-x64.msi`.
- Todo push na `main` gera uma Release com o MSI pelo GitHub Actions.

## Licença

MIT. Autor: Jean Fernandes ([@jeansf](https://github.com/jeansf)).

Os ícones da bandeja usam a biblioteca [ManagedShell](https://github.com/cairoshell/ManagedShell) (Apache-2.0).
