# Claude Island

Uma "ilha dinâmica" para o Windows com a cara do Claude (rostinho que pisca e "pensa").

## Baixar

**[Baixar o instalador](https://github.com/PePeBR-dev/claude-dynamic-island/releases/latest/download/Claude-Dynamic-Island.zip)** (Windows 10 versão 2004 ou mais nova, ou Windows 11, 64 bits)

1. Clique com o botão direito no ZIP e escolha **Extrair tudo**.
2. Abra a pasta e dê dois cliques em `Instalar.bat`.

O Windows pode avisar que não conhece o programa, porque ele não tem assinatura digital paga.

## O que tem

| Aba | O que faz |
|---|---|
| 🎵 Música | Botão **＋** adiciona a música que está tocando a uma playlist do Spotify. Capa, título, play/pause/próxima/anterior, barra de progresso, volume geral, hora e data. Usa a sessão de mídia do Windows → funciona com **Spotify** (app ou web), YouTube etc., sem chave de API |
| 🔊 Volume | Volume geral + **um slider por app** (Chrome, Spotify, jogos…) com botão de mudo, e escolha da saída de som (alto-falante, fone, headset, TV) |
| 📅 Agenda | Calendário do mês, relógio grande, clima e eventos do **Google Agenda** |
| 💬 Chat | Chat com streaming (Claude, ChatGPT, Gemini ou Groq). **Botão de microfone 🎙️**: clique, fale, fique em silêncio — ele transcreve e responde. Opcionalmente envia contexto (música, agenda, clima, desempenho) |
| ✦ IAs | Conecta Claude, ChatGPT, Gemini e Groq, escolhe o modo (automático grátis ou uma IA fixa), testa a IA e ajusta a voz |
| 📊 PC | CPU, RAM, GPU, disco, download e upload em tempo real |
| 🎧 Discord | Canal de voz atual com a foto de quem está nele, anel verde em quem fala e botões redondos de microfone, fone, câmera e sair. Aparece depois de conectar |
| ⚙️ Config | API key, cidade do clima, modo de visibilidade, iniciar com o Windows, Google |

Em ⚙️ → *Organizar e esconder abas*, arraste para mudar a ordem e use o olho para esconder. Trocar de aba só passando o mouse é opcional e vem desligado. *Mostrar só Spotify e YouTube Music* faz a música ignorar vídeos do navegador. Se o Windows não entregar a capa, a ilha a busca no Spotify (se estiver conectado).

## Comandos por voz ou texto ("abra o Spotify e toque minhas curtidas")

No chat (digitando, no 🎙️ ou com o atalho de voz) você pode **pedir uma ação** e a IA executa. Exemplos:

* "Abra o Spotify e toque minhas curtidas" · "Toque minhas curtidas embaralhadas"
* "Abra o YouTube no Brave" · "Pesquise receita de bolo no YouTube no Chrome"
* "Abra a calculadora" · "Abra o Discord"
* "Toque Bohemian Rhapsody no Spotify"
* "Pausa a música" · "Próxima" · "Põe o volume em 30" · "Silencia o som"

Como funciona: a IA responde e, junto, escreve comandos de uma **lista fixa** (abrir programa, abrir site/pesquisa em um navegador, controlar mídia, volume, Spotify). O app tira esses comandos do texto e executa só eles; o resultado aparece no chat com ✓ ou ✗. A IA **não** consegue apagar arquivos, desligar o PC nem rodar código. Dá para desligar em ⚙ Configurações → *Deixar a IA controlar o PC*.

* **Programas**: usa a lista "Iniciar" do Windows (o primeiro uso leva ~1 s para carregá-la).
* **Navegadores** reconhecidos: Brave, Chrome, Edge, Firefox, Opera, Vivaldi. Sem navegador no pedido, usa o padrão do Windows.
* **Spotify (tocar curtidas / tocar música)**: usa a API do Spotify, que exige **conta Premium** e permissões novas. Se você já tinha conectado o Spotify, vá em ⚙ Configurações → Spotify → **Reconectar** e autorize de novo. Sem isso (ou sem Premium), a ilha abre as Músicas Curtidas no app e você só aperta o play.
* Com várias IAs ligadas, o modo automático também serve para comandos; IAs menores podem errar o formato — se algo não executar, tente de novo ou use uma IA mais forte.

## Comportamento de aparecer/sumir

* **Desktop limpo** (nenhum app ou pasta aberto/visível): a pílula fica visível no topo central.
* **Algum app ou pasta aberto**: a ilha some. Encoste o mouse na borda superior, no centro da tela, e ela desce; passe o mouse sobre ela para expandir.
* Ao tirar o mouse, ela volta a se esconder. Se você estiver digitando no chat ou arrastando um slider, ela espera.
* Ícone na bandeja (perto do relógio) permite forçar: automática / sempre visível / só no mouse.

## Como rodar

**Jeito fácil:** dê dois cliques em `Abrir-Claude-Island.bat`. Ele fecha a versão antiga, compila, instala em `%LocalAppData%\ClaudeIsland\app` e abre a ilha. Ele abre a ilha pelo Explorador do Windows, então pode fechar a janela preta (fechar o cmd não fecha a ilha; `Iniciar-sem-compilar.bat` só abre, sem compilar). Pode fechar a janela preta: a ilha continua rodando (para sair, use o ícone da bandeja). Para atualizar no futuro, extraia o zip novo e rode o `.bat` de novo.

**Jeito manual:**

1. Instale o **.NET 8 SDK** (https://dotnet.microsoft.com/download).
2. Na pasta do projeto: `dotnet run -c Release`
   Para gerar um executável: `dotnet publish -c Release -r win-x64 --self-contained false`
   (sai em `bin/Release/net8.0-windows10.0.19041.0/win-x64/publish/`).

## Configuração

**IAs (⚙ Configurações → Escolher IA)** – cole a chave de cada IA que quiser usar. Ficam criptografadas (DPAPI) em `%AppData%\ClaudeIsland\settings.json`. Também valem as variáveis de ambiente `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `GEMINI_API_KEY` e `GROQ_API_KEY`.

| IA | Onde pegar a chave | Obs. |
|---|---|---|
| Groq | https://console.groq.com/keys | plano grátis, muito rápida; também faz a transcrição de voz (Whisper) |
| Gemini | https://aistudio.google.com/apikey | plano grátis; também transcreve voz |
| ChatGPT | https://platform.openai.com/api-keys | pago; também transcreve voz |
| Claude | https://console.anthropic.com/settings/keys | pago; **não** transcreve voz |

*Automático*: tenta Groq → Gemini → ChatGPT → Claude (só as que têm chave); se uma falha ou bate no limite, passa para a próxima e mostra "via X" embaixo da resposta. *Eu escolho*: usa só a IA selecionada. Os nomes de modelo são editáveis (os padrões podem envelhecer: confira no painel de cada empresa).

**Voz** – precisa de uma chave da Groq, OpenAI ou Gemini (nessa ordem de preferência). Clique no 🎙️ do chat, fale e fique ~1,5 s em silêncio: ele para, transcreve e envia. **Atalho de teclado**: por padrão **Pause/Break** (troque em ⚙ Configurações → Microfone e voz → *Atalho de teclado*). De qualquer programa, um toque abre a ilha, ouve, e quando você silencia ela transcreve e responde; um segundo toque encerra a escuta na hora. A tecla escolhida fica reservada para a ilha (outros programas não a recebem). Em *Microfone*, troque de dispositivo se o padrão não for o certo. Dá para desligar o envio automático e o "parar no silêncio" em ⚙ Configurações → Microfone e voz. Se o Windows pedir, libere o microfone para apps da área de trabalho.


**Google Agenda**
1. https://console.cloud.google.com → crie um projeto → ative a **Google Calendar API**.
2. Tela de consentimento OAuth → tipo *Externo* → adicione seu e-mail em "Usuários de teste".
3. Credenciais → *Criar credenciais* → **ID do cliente OAuth** → tipo **App para computador**.
4. Baixe o JSON, renomeie para `credentials.json` e coloque em `%AppData%\ClaudeIsland\`.
5. Aba ⚙️ → **Conectar** (abre o navegador para você autorizar leitura e criação/remoção de eventos). Na Agenda, use **+** para adicionar e **×** para remover um evento. A nova permissão pede autorização novamente na primeira conexão.

**Spotify (adicionar à playlist)**
1. Entre em https://developer.spotify.com/dashboard e crie um app (marque *Web API*).
2. Em *Redirect URIs* coloque exatamente `http://127.0.0.1:8888/callback` e salve.
3. Copie o **Client ID** do app. (Em modo de desenvolvimento o Spotify exige que o dono do app tenha Premium; outros usuários precisam estar em *User Management*.)
4. Na ilha: ⚙️ → *Spotify* → cole o Client ID → **Salvar e conectar** → autorize no navegador.
5. Na aba Música, clique no **＋**, escolha a playlist (a última usada fica em primeiro, com ★). Só aparecem playlists que você pode editar.

**Discord (canal de voz)**
1. Com o Discord aberto no PC, entre em https://discord.com/developers/applications e clique em *New Application*.
2. Na página *OAuth2*, ligue **Public Client**, adicione o Redirect `http://127.0.0.1` e salve.
3. Copie o **Client ID** dessa mesma página.
4. Na ilha: ⚙️ → *Discord* → cole o Client ID → **Salvar e conectar** → clique em *Autorizar* na janela que o Discord mostra.

O Discord não informa se a câmera está ligada: a ilha conta os cliques feitos nela, então ligar ou desligar pelo próprio Discord pode deixar o ícone trocado até a próxima chamada. Se o portal disser *nome inválido*, escolha outro nome para o app.

O Discord só libera o controle de voz para o dono do app e para quem ele convidar como testador, então cada pessoa cria o seu. Só funciona com o programa do Discord, não com o site.

**Dock (barra de tarefas pequena)** – em ⚙️ → *Dock*, marque **Ativar o dock**. Use **Importar apps fixados do Windows** para trazer os atalhos da pasta de fixados; como o Windows não documenta uma API pública para recuperar a ordem visual exata, a importação organiza os atalhos alfabeticamente. Ao detectar um app recém-aberto ou ao clicar para abrir/restaurar/minimizar, o ícone dá um salto animado estilo macOS. A animação da janela externa continua sendo controlada pelo Windows e pelas configurações de efeitos visuais do sistema. Aparece uma pílula preta, centralizada na base da tela, com o botão Iniciar, os apps fixados e os apps abertos (a bolinha embaixo indica que está aberto; a comprida, que é o app em foco). Clique abre/minimiza (com várias janelas, alterna entre elas), clique do meio abre outra janela, clique direito fixa/desafixa, move ou fecha. **Escolher a posição:** arraste um ícone para a esquerda ou direita e solte onde quiser (os vizinhos se afastam para abrir espaço); ou use o clique direito → *Mover para a esquerda / direita / início / fim*. Mover um app o **fixa** naquela posição: ele fica no mesmo lugar mesmo fechado, e os apps abertos não fixados aparecem depois dos fixados. A ordem fica salva em `settings.json` (`DockPinned`). Apps da Microsoft Store sem caminho de executável não podem ser fixados/movidos. Some sozinha quando há app em tela cheia. *Esconder a barra de tarefas do Windows* deixa só o dock; a Claude Island tenta expandir a área útil do monitor principal e verifica se o Explorer restaurou a faixa reservada. O Windows ainda pode impor limitações em configurações com múltiplos monitores ou políticas do Explorer. A bandeja e o relógio do Windows ficam escondidos junto: desmarque a opção para trazê-los de volta (a ilha também mostra hora e bateria). Se o app for encerrado de forma abrupta, a barra volta na próxima vez que a ilha abrir.

**Memória (RAM)** – a ilha usa GC de estação de trabalho com `ConserveMemory`, solta a tela da aba e para os leitores de volume/desempenho enquanto está recolhida, fecha os sensores de hardware quando você sai da aba PC, só conecta no Google Agenda quando alguém precisa dele e, depois de alguns segundos parada, devolve a memória ao Windows (o número do Gerenciador de Tarefas cai bastante). Ao abrir a ilha, parte volta por alguns instantes: é normal.

**Clima** – Open-Meteo, sem chave. Em branco, detecta a cidade pelo IP; ou digite a cidade nas configurações.

**Temperatura da CPU / GPU** – a leitura de alguns sensores só funciona rodando como administrador. Sem isso, CPU/RAM/disco/rede funcionam normalmente e o que faltar aparece como "indisponível".

## Estrutura

```
App.xaml(.cs)          estilos globais, bandeja, instância única
MainWindow.xaml(.cs)   a ilha: estados Hidden/Collapsed/Expanded e animações
Services/              Media, Audio, Stats, Weather, Agenda, WindowWatcher, AppSettings,
                       AiCatalog/AiClient/ClaudeService (várias IAs), VoiceService (microfone), HotkeyService, SpotifyService, DockService + DockWindow, MemoryTrimmer
Views/                 uma UserControl por aba
Controls/ClaudeFace    o rostinho
```

Para mudar a "cara": edite `Controls/ClaudeFace.xaml` (cor `#D97757`, tamanho e posição dos olhos/boca).
Para ajustar a sensibilidade do topo: `HotHalfWidth` em `MainWindow.xaml.cs`.

## Créditos

* Inspirado no [DynamicWin](https://github.com/FlorianButz/DynamicWin), de Florian Butz.
* Projeto pessoal e não oficial, sem vínculo com a Anthropic. Claude e seu logotipo pertencem à Anthropic.
