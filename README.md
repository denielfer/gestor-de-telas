# Gestor de Telas

Aplicativo para Windows que reúne, em uma janela e um ícone na bandeja, o que falta para usar bem várias telas e telas de toque:

- **Alt+Tab com miniaturas** das janelas recentes, no lugar do Alt+Tab do Windows.
- **Win+Tab com mapa das telas** e das áreas de trabalho, para arrastar janelas de uma para outra.
- **Teclado virtual** no estilo de celular, que abre sozinho ao tocar num campo de texto e aceita digitar deslizando o dedo.
- **Controle dos monitores**: ligar e desligar telas, resolução, Hz, HDR, orientação, posição e tela principal.
- **Brilho, contraste e cores** do monitor pelo PC, com perfis de imagem.

![Alt+Tab do Gestor de Telas, com seis janelas em miniatura](docs/imagens/alt-tab.png)

A interface existe só em português. As imagens desta página usam janelas e telas fictícias.

## Requisitos

- Windows 10 ou 11.
- [SDK do .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0), porque o app é compilado no seu PC. Ainda não há versão pronta para baixar.
- Tela de toque, só para os recursos de toque.
- Monitor com DDC/CI, só para brilho, contraste e cores. Alguns monitores têm essa opção no próprio menu, e ela precisa estar ligada.

## Instalar e abrir

1. Baixe o projeto pelo botão **Code → Download ZIP** e extraia, ou use `git clone https://github.com/denielfer/gestor-de-telas.git`.
2. Abra `iniciar.bat`. Ele compila o app na pasta `dist` e o abre.
3. Nas próximas vezes, abra direto `dist\TelaPortatil.exe` (o nome anterior do app). Mantenha a pasta `dist` completa.

Para atualizar, baixe a versão nova e abra `iniciar.bat` de novo. Ele fecha o app aberto antes de compilar.

Fechar a janela no **X** mantém o app na bandeja, perto do relógio. Dois cliques no ícone abrem a janela; para encerrar, clique nele com o botão direito e escolha **Sair**. Para abrir junto com o Windows, marque **Iniciar com o Windows** nesse menu.

## Alt+Tab e Win+Tab

Os dois vêm ligados e funcionam em qualquer PC, com ou sem tela de toque.

- **Alt+Tab** mostra as janelas recentes em miniaturas ao vivo, da última usada para a mais antiga. Com mais de uma tela, cada miniatura diz em qual tela a janela está.
- **Win+Tab** mostra o mapa das telas, com as janelas de cada uma, e as áreas de trabalho do Windows.

![Win+Tab com três telas e duas áreas de trabalho](docs/imagens/win-tab.png)

| Ação | Como |
|---|---|
| Escolher a janela | Tab, Shift+Tab, setas, clique ou toque |
| Ir para a escolhida | solte o Alt ou o Win, ou aperte Enter |
| Sair sem trocar | Esc |
| Fechar uma janela | **×** na miniatura |
| Mover para outra tela | no Win+Tab, arraste a miniatura até a tela ou aperte o número dela (1 a 9) |
| Mover para outra área de trabalho | no Win+Tab, arraste a miniatura até a área |
| Criar, trocar ou fechar uma área | no Win+Tab, use **+**, clique na área ou use **×** |

Com o dedo, segure a miniatura um instante antes de arrastar.

Diferente do Windows, soltar a tecla Win já vai para a janela escolhida. Para o painel continuar aberto, abra-o pela bandeja, em **Telas e áreas de trabalho (Win+Tab)**, ou pelo botão **Telas** da faixa de atalhos.

Para voltar ao Alt+Tab ou ao Win+Tab do Windows, desligue **Alt+Tab próprio** ou **Win+Tab com telas** na aba **Tela portátil**, ou desmarque a opção no menu da bandeja.

**Limites:** com uma janela de administrador em foco, vale o alternador do Windows, a menos que o app também rode como administrador (veja [Administrador](#administrador)). As áreas de trabalho usam um caminho direto feito para o Windows 11 24H2; em outras versões o app recorre aos atalhos do Windows, e o painel pode fechar ao mover uma janela ou ao criar ou fechar uma área.

## Tela portátil e teclado

Na aba **Tela portátil**, escolha primeiro qual é a sua tela de toque. Sem isso, a faixa de atalhos e o teclado não aparecem.

![Aba Tela portátil, com a lista de janelas e o mapa de monitores](docs/imagens/tela-portatil.png)

- **Toque caindo na tela errada:** use **Configurar toque**, que abre o assistente do Windows para associar o toque à tela certa.
- **Trazer janelas:** clique em **Trazer** ou arraste a janela da lista até o mapa. **Identificar** mostra o número em cada tela.
- **Faixa de atalhos:** fica no canto da tela portátil, com **Janelas**, **Telas** e **Teclado**.
- **Teclado automático:** abre quando você toca, com o dedo, num campo de texto da tela portátil.
- **Digitar deslizando:** passe o dedo pelas letras sem levantar. Outras opções de palavra aparecem acima das teclas. Parar um instante sobre uma letra dá preferência às palavras que a contêm.
- **Acentos e símbolos:** segure a tecla.

A lista de palavras funciona sem internet.

![Teclado virtual com uma palavra escrita deslizando o dedo](docs/imagens/teclado.png)

## Controle de telas

Na aba **Controle de telas**, a lista de monitores e os ajustes ficam na mesma página. O guia completo está em [docs/controle-telas.md](docs/controle-telas.md).

- **Ligar e desligar telas:** marque as que devem ficar ativas e clique em **Aplicar seleção**. O menu da bandeja também faz isso.
- **Resolução, Hz, HDR, orientação e posição:** clique em **Ajustar** ao lado da tela, mude o que quiser e clique em **Aplicar ajustes**.
- **Brilho:** cada tela tem um controle na lista e um **teto**, que limita o brilho máximo.
- **Menu do monitor:** Ctrl + Alt + F9 abre, na tela onde está o mouse, os controles de brilho, contraste, cores e HDR, e três perfis de imagem por monitor (**Jogo**, **Leitura** e **Noite**), que começam vazios.
- **Restaurar o layout:** Ctrl + Alt + F10 volta ao layout que o app guardou quando você ligou ou desligou telas por ele. Sem isso, não há layout guardado para restaurar.

Os dois atalhos podem ser trocados ou removidos no rodapé da aba.

<p>
  <img src="docs/imagens/controle-telas.png" width="480" alt="Aba Controle de telas, com brilho, mapa e ajustes dos monitores">
  <img src="docs/imagens/menu-monitor.png" width="340" alt="Menu do monitor, com brilho, contraste, cores, HDR e perfis">
</p>

### Se a tela ficar preta ou errada

Não clique em nada e espere 20 segundos: sem a sua confirmação, a seleção de telas e os ajustes voltam sozinhos ao que eram, mesmo se o app travar. Se não voltarem, aperte **Win + P** e escolha **Estender**.

O HDR ligado pelo menu do monitor vale na hora, sem essa confirmação.

### O que o app muda sozinho

- **Resolução e Hz:** o app lembra o modo de cada monitor e o reaplica se o monitor voltar diferente, por exemplo ao trocar de porta. Vem ligado; desmarque **Lembrar resolução e Hz de cada monitor** no rodapé da aba ou na bandeja.
- **Brilho:** depois que você escolhe um brilho pelo app, ele é reenviado ao abrir o app, ao desbloquear o PC, ao voltar da suspensão e quando as telas mudam. Um ajuste feito nos botões do monitor é desfeito nessas horas, então mude o brilho pelo app.

## Administrador

A opção **Executar como administrador**, no menu da bandeja, vem desligada. Ela serve para o Alt+Tab, o teclado e a movimentação de janelas alcançarem também as janelas abertas como administrador, como o Gerenciador de Tarefas.

Ligada, ela pede a permissão do Windows (UAC) e cria duas tarefas agendadas, `TelaPortatil_Interactive` e `TelaPortatil_Tray`, que depois abrem o app elevado sem novo aviso. **Isso tem um risco:** se o executável fica numa pasta que a sua conta pode alterar, outro programa da mesma conta pode trocá-lo e ganhar administrador. Só ligue a opção com a pasta `dist` num lugar protegido, como `Program Files`.

Desligar a opção remove as tarefas, e o app deixa de rodar como administrador na próxima vez que for aberto. Se ele não estiver elevado nesse momento, o Windows pode recusar a remoção sem aviso; confira no Agendador de Tarefas.

## Privacidade

O app não usa a internet e não grava o que você digita. Para funcionar, ele:

- **percebe Alt+Tab e Win+Tab** com um gancho global de teclado, ativo só com uma dessas substituições ligada;
- **percebe toques em campos de texto** com um gancho global de mouse, ativo só com o teclado automático ligado;
- **lê o campo em foco** enquanto o teclado virtual está aberto, para mostrar a prévia do texto. Campos de senha não são lidos.

Um log diário fica em `%LOCALAPPDATA%\TelaPortatil\logs`, por 14 dias. Ele não tem títulos de janela nem texto digitado, mas guarda nomes de apps, de monitores e de áreas de trabalho, além da pasta do programa, que pode conter o seu nome de usuário. Revise o arquivo antes de anexá-lo a uma issue.

## Desinstalar

1. Se **Executar como administrador** estiver ligada, desligue-a na bandeja e espere alguns segundos.
2. Desmarque **Iniciar com o Windows** na bandeja e escolha **Sair**.
3. No Agendador de Tarefas, apague `TelaPortatil_Interactive` e `TelaPortatil_Tray`, se ainda existirem.
4. Apague as configurações, em `%LOCALAPPDATA%\TelaPortatil` e `%LOCALAPPDATA%\ControleTelas`.
5. Apague a pasta do projeto.

As telas ficam como estavam: o layout é do Windows, e brilho, contraste e cores são do monitor. Para só voltar às configurações iniciais, feche o app em **Sair** e faça o passo 4.

## Desenvolvimento

Estrutura do código, testes, log e opções de linha de comando estão em [docs/desenvolvimento.md](docs/desenvolvimento.md).

## Créditos

As interfaces internas de áreas de trabalho virtuais usam os GUIDs e nomes documentados em [MScholtes/VirtualDesktop](https://github.com/MScholtes/VirtualDesktop) (licença MIT).

## Licença

O código está sob a licença [MIT](LICENSE). A exceção é a lista de palavras `src/TelaPortatil/Assets/palavras-pt-br.txt`, sob [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/): veja a origem e as alterações em [palavras-pt-br.LEIAME.txt](src/TelaPortatil/Assets/palavras-pt-br.LEIAME.txt).
