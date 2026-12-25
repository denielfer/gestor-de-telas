# Controle de Telas

Este documento descreve o painel de monitores do Gestor de Telas (aba **Controle de telas**). O código fica em `src/ControleTelas` e os testes em `tests/ControleTelas.Tests`.

Aplicativo para Windows 10/11 que permite desativar monitores da área de trabalho e restaurar o layout anterior. Feito em C# / WPF, com .NET 10 e a API CCD do Windows (`QueryDisplayConfig` / `SetDisplayConfig`), sem dependência de NVIDIA, AMD ou Intel.

## Usar

1. Abra o Gestor de Telas (`iniciar.bat` na raiz) e vá à aba **Controle de telas**.
2. A lista mostra os monitores detectados nas saídas da placa, inclusive os desativados, com nome, saída HDMI/DisplayPort, resolução, frequência e estado.
3. Desmarque a tela que deseja desativar (por exemplo, a 3840 × 2160). Deixe pelo menos uma marcada.
4. Clique em **Aplicar seleção** e depois em **Manter configuração** dentro de 20 segundos.
5. Para reativar uma tela, marque a tela **Desativada** que continua na lista e clique em **Aplicar seleção**. Cada tela pode ser reativada individualmente. Também é possível alternar cada tela pelo menu da bandeja.
6. **Restaurar layout original** restaura o conjunto original completo. Também é possível restaurar pelo menu da bandeja ou por **Ctrl + Alt + F10** enquanto o app estiver aberto (o atalho pode ser trocado; veja [Atalhos](#atalhos)).

A última tela marcada fica protegida contra desmarcação. Para trocá-la por outra, marque primeiro a outra tela e depois desmarque a anterior. A bandeja também bloqueia desativar a última tela ativa, e a aplicação da configuração recusa qualquer conjunto sem monitor conectado ativo.

## Resolução, Hz, HDR e organização

Os ajustes ficam na mesma página da lista de telas, logo abaixo dela. **Ajustar** ao lado de uma tela ativa a seleciona nos ajustes; **Ajustar resolução, Hz, HDR e posição** na bandeja abre a janela já na seção de ajustes. **Descartar ajustes** volta os controles à configuração atual sem aplicar nada. A seção de ajustes oferece:

- Resoluções e frequências anunciadas pelo driver via DXGI, incluindo taxas fracionárias como 59,94 Hz. A lista de Hz acompanha a resolução selecionada.
- Orientação em paisagem, retrato de 90°, paisagem invertida ou retrato de 270°.
- **Usar HDR**, quando o Windows informa suporte e permite a alteração. O aplicativo distingue HDR de gama de cores ampla (WCG), mostra o estado atual e os bits por canal informados pelo driver. Em telas sem HDR, ou com bloqueio do Windows, o controle fica desabilitado.
- Mapa com seleção e arraste das telas, com encaixe nas bordas ao soltar.
- Campos **X / Y** em pixels e encaixe à direita, à esquerda, acima ou abaixo de outra tela.
- **Definir como principal**, que move a origem `(0, 0)` para a tela escolhida, mantendo a disposição relativa.
- **Organizar em linha**, para reconstruir um layout contínuo sem sobreposição.

Selecione o monitor na lista ou no mapa. Edite os controles e clique em **Aplicar ajustes**, depois em **Manter configuração** dentro de 20 segundos, na confirmação exibida sobre a própria seção de ajustes. Confirmar atualiza a lista e os ajustes; reverter mostra os valores restaurados. Durante a aplicação e confirmação, a lista, sair e trocar para a aba Tela portátil ficam bloqueados; da mesma forma, enquanto uma seleção de telas é aplicada, os ajustes ficam bloqueados. Alterações no mapa e nos campos não são aplicadas imediatamente. Para configurar um monitor desativado, ative-o primeiro na lista.

Antes de aplicar, o app relê o estado do driver e combina apenas os campos que você editou com a configuração atual. Por exemplo, ativar HDR preserva uma mudança externa de Hz ou posição que você não editou. A leitura inicial de HDR é compartilhada entre a interface e o backup para evitar divergência entre consultas durante uma transição do driver.

Se uma tela for conectada, desconectada ou desativada, a página se atualiza sozinha enquanto estiver visível; **Atualizar**, no topo, força a leitura. Os ajustes pendentes ainda compatíveis são mantidos nas telas presentes; revise o mapa, a resolução, os Hz e o HDR antes de aplicar. Modos que deixaram de ser anunciados pelo driver voltam ao modo atual após essa atualização. Aplicar uma seleção de telas ou restaurar o layout original descarta os ajustes pendentes.

O layout precisa manter as telas encostadas por bordas, sem sobreposição. Telas duplicadas compartilham uma área de desktop e precisam de resolução e posição compatíveis; alterações incompatíveis são recusadas. O driver valida o conjunto final de resolução, frequência e orientação, que pode sofrer restrições de cabo, largura de banda ou modo HDR. A aplicação confere o resultado real e reverte se o driver não mantiver os ajustes pedidos.

Na troca de orientação, o driver pode recalcular os detalhes internos do modo. O app confere resolução, Hz, rotação, posições e HDR após aplicar; qualquer diferença em relação ao pedido causa reversão antes da confirmação.

A reversão independente inclui os estados de HDR anteriores. No Windows recente, o aplicativo usa a API específica de HDR; em versões anteriores, usa a API de cor avançada quando ela representa HDR. Os ajustes não alteram a escala de DPI, calibração ou recursos específicos do painel do fabricante. O brilho tem controle próprio na lista de telas (veja abaixo).

O aplicativo consulta as saídas do driver usando `QDC_ALL_PATHS`, e não apenas as telas ativas. As telas desativadas continuam aparecendo na lista e na bandeja. Telas fisicamente desconectadas ficam indicadas como **Desconectada** e só podem ser reativadas após serem reconectadas. A numeração de conectores é a informada pelo driver; não corresponde necessariamente à ordem das portas na carcaça.

O aplicativo atualiza a resolução e a frequência automaticamente, inclusive após mudanças nas Configurações do Windows. O valor em Hz representa o sinal físico do monitor; taxas fracionárias são exibidas com até duas casas decimais. Para telas desativadas, mostra a configuração salva, não uma medição de sinal ativo.

Com a janela visível, as notificações de mudança do Windows são agrupadas por 500 ms e o app consulta o driver a cada 5 segundos como verificação complementar. Na bandeja, não há consultas automáticas, nem ao iniciar minimizado nem ao receber notificações de mudança: os dados são consultados ao abrir a janela ou o menu do ícone. As exceções são o brilho e a resolução por monitor: se algum brilho foi escolhido no app, ao iniciar, a cada mudança de telas, ao voltar da suspensão e quando a tela liga de novo, ele lê as telas e reaplica o brilho salvo (veja Brilho); e, com **Lembrar resolução e Hz de cada monitor** ligado, ao iniciar e a cada mudança de telas ele confere o modo de cada monitor (veja Resolução e Hz por monitor). Clicar em **Atualizar** também consulta o estado atual. Cada consulta reaproveita a identificação dos monitores dentro da própria leitura, sem manter esses dados em cache entre atualizações. No mapa, o arraste reutiliza os controles e move apenas a representação da tela selecionada.

**Minimizar para bandeja**, minimizar a janela ou fechar no **X** mantêm o aplicativo e o atalho ativos. O ícone de monitor aparece perto do relógio (pode estar no menu de ícones ocultos do Windows). Dê dois cliques nele para abrir a janela, ou clique com o botão direito para ativar/desativar uma tela, restaurar o layout ou configurar a inicialização. Use **Sair** nesse menu para encerrar o aplicativo. A configuração confirmada e o backup são mantidos. Se o atalho já estiver em uso, a janela informa isso.

Marque **Iniciar com o Windows, minimizado na bandeja** na janela ou **Iniciar com o Windows** no menu da bandeja para iniciar após entrar na sua conta. A opção usa a chave `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, valor `ControleTelas`, com o caminho absoluto do executável e `--tray`. Desmarcar remove essa entrada. Se mover a pasta do app, ative a opção novamente pelo novo executável. A inicialização não aplica nem restaura layouts automaticamente; a única coisa que pode mudar sozinha é a resolução e o Hz de um monitor que esteja fora do modo lembrado (veja Resolução e Hz por monitor).

O app remove as telas desmarcadas do conjunto de saídas ativas do Windows. A alimentação elétrica do monitor é controlada pelo próprio monitor; normalmente ele entra em espera ao perder o sinal. A economia de recursos e o ganho de FPS dependem da GPU, dos modos de vídeo e do conteúdo que estava sendo exibido. Não há promessa de ganho específico. O programa não pausa vídeos ou encerra aplicativos que estavam na tela desativada.

## Brilho

Cada tela ativa mostra, na própria linha da lista, um controle **BRILHO** (0–100) e um **TETO**. O brilho vai na hora para o monitor pelo cabo (DDC/CI, código VCP 0x10), sem confirmação, e funciona também com HDR ligado nas telas que respeitam esse comando.

O teto define quanto do brilho do monitor o 100% do controle representa. Com teto de 50%, o controle continua indo de 0 a 100, mas o monitor recebe de 0 a 50; com 30%, de 0 a 30. O texto ao lado do controle mostra o valor enviado (por exemplo, `100%  ·  monitor 50`).

As escolhas ficam em `%LOCALAPPDATA%\ControleTelas\brilho.json`, por monitor. Depois de escolhido no app, o brilho salvo é a referência: ao iniciar o app, ao abrir a lista, ao reconectar uma tela, ao voltar da suspensão, ao desbloquear o PC e quando a tela liga de novo (fim do tempo de tela desligada), o app reaplica o salvo. Nesses eventos ele reenvia o valor mesmo quando o monitor já o informa, porque alguns respondem o valor antigo depois de acordar com outro brilho na tela; ao abrir a lista, só escreve se o valor for diferente. Como alguns monitores só respondem ou só trocam o brilho alguns segundos depois de acordar, o envio se repete de 0,3 a 60 s após cada evento. Cada reaplicação fica registrada no log do Gestor de Telas (linhas `brilho (...)`). Para mudar o brilho, use o controle no app; um ajuste pelo menu do monitor será desfeito no próximo desses eventos. Telas que não respondem ao DDC/CI mostram um aviso no lugar do controle. Isso pode acontecer de vez em quando mesmo em telas compatíveis; **Atualizar** tenta de novo.

Para conferir sem a interface, `ControleTelas.Tests.dll --brightness-live <arquivo.png>` lê cada tela com o código do app, regrava o mesmo valor (sem mudança visível) e desenha as linhas de brilho no PNG.

## Menu do monitor

**Ctrl + Alt + F9** abre um menu sobre a tela onde está o mouse, no lugar do menu do próprio monitor. O mesmo atalho, **Esc** ou um clique fora fecham. Também dá para abrir por **Abrir menu do monitor**, no rodapé da página, ou pela bandeja. Setas para cima e para baixo escolhem o ajuste; para os lados, mudam o valor.

O menu mostra só o que o monitor responde por DDC/CI: brilho (VCP 0x10), contraste (0x12) e vermelho, verde e azul (0x16, 0x18 e 0x1A). As mudanças valem na hora. **Desfazer mudanças** volta aos valores de quando o menu abriu, inclusive o HDR.

- O brilho é o mesmo da lista: respeita o teto escolhido lá e passa a ser o valor salvo e reaplicado.
- Contraste e cores ficam guardados no próprio monitor; o app não os reaplica sozinho.
- **HDR** liga e desliga na hora o HDR do Windows naquela tela, sem a confirmação da seção de ajustes, e funciona mesmo se o monitor não responder por DDC/CI. A imagem pode apagar por instantes. Depois da troca o app relê brilho, contraste e cores, porque muitos monitores guardam outros valores para o HDR. Em telas sem suporte, ou com bloqueio do Windows, o controle aparece desabilitado. O HDR não entra nos perfis.
- **Jogo**, **Leitura** e **Noite** começam vazios. Ajuste a imagem e clique em **Salvar aqui**; para trocar um perfil já salvo, o botão pede um segundo clique. Os perfis são por monitor (modelo e número de série do EDID, sem a porta) e ficam em `%LOCALAPPDATA%\ControleTelas\perfis-de-imagem.json`.

O menu é uma janela do Windows: um jogo em tela cheia exclusiva pode ficar por cima dele. Em janela sem bordas, ele aparece normalmente.

Para conferir num monitor real, `ControleTelas.Tests.dll --menu-live <arquivo.png>` abre o menu por instantes na tela principal, muda o contraste em 5, desfaz e grava a imagem do menu. `--hdr-live <arquivo.png>` faz o mesmo com o HDR, na primeira tela que o permite; a imagem apaga por instantes duas vezes.

## Atalhos

No rodapé da página ficam os atalhos de **Restaurar layout original** (padrão Ctrl + Alt + F10) e do **menu do monitor** (padrão Ctrl + Alt + F9). Clique num deles e pressione a combinação nova; ela passa a valer quando a tecla é solta. **Esc** cancela. **Limpar**, ou Backspace durante a troca, deixa a ação sem atalho.

- A combinação precisa de pelo menos dois entre Ctrl, Alt, Shift e Win, ou de uma tecla F1–F24, porque um atalho global deixa de chegar aos outros programas. Tab e Alt + F4 são recusados.
- Se o Windows ou outro programa já usa a combinação, o app avisa e mantém a anterior.
- As escolhas ficam em `%LOCALAPPDATA%\ControleTelas\atalhos.json`. Sem esse arquivo, valem os padrões.

## Resolução e Hz por monitor

O Windows guarda resolução e Hz por combinação de telas conectadas, e a porta entra nessa conta. Ligar um monitor em outra porta, ou junto de outro monitor principal, cria uma combinação que o Windows não conhece, e o monitor volta no modo padrão do driver, que pode ter outra resolução ou frequência.

Com **Lembrar resolução e Hz de cada monitor, mesmo em outra porta ou com outras telas** marcado (no rodapé da página ou no menu da bandeja; vem ligado), o app identifica cada monitor pelo modelo e pelo número de série do EDID (por exemplo `ABC1234/SN-0001`), sem a porta. Ao iniciar e a cada mudança de telas, mesmo na bandeja, ele lê o modo que o Windows salvou para a combinação atual (`QDC_DATABASE_CURRENT`) e:

- enquanto o monitor continua conectado, guarda qualquer mudança de resolução ou Hz salva no Windows, feita pelo app, pelas Configurações do Windows ou pelo painel do driver. Modos temporários, como o de um jogo em tela cheia exclusiva, não são gravados pelo Windows e não entram;
- quando o monitor aparece (foi conectado, reativado ou o app acabou de abrir) num modo diferente do guardado, aplica o guardado e o salva no Windows para essa combinação, sem pedir confirmação. As telas vizinhas são deslocadas para continuarem encostadas. Na vez seguinte, o próprio Windows já lembra.

Se o modo guardado não existir na conexão nova (cabo ou porta com menos banda), nada muda e o log registra o motivo. Um monitor visto pela primeira vez é registrado com o modo que estiver usando. Dois monitores idênticos sem número de série no EDID não têm como ser distinguidos e ficam de fora. Desmarcar a opção desliga a reaplicação; os modos continuam sendo guardados, para valerem se a opção for ligada de novo.

Os modos ficam em `%LOCALAPPDATA%\ControleTelas\modos-por-monitor.json`, junto com a opção. Cada registro ou reaplicação fica no log do Gestor de Telas (linhas `modo (...)`). Para conferir sem mudar nada, `ControleTelas.Tests.dll --modes-live` mostra a identidade e o modo salvo de cada tela ativa, o que está guardado, e pede ao driver que valide (sem aplicar) uma troca de modo pelo mesmo caminho da reaplicação.

## Restauração e segurança

- O layout é aplicado com `SDC_SAVE_TO_DATABASE`, para atualizar também a configuração persistente do Windows usada ao retomar da suspensão. Cancelar ou deixar a confirmação expirar restaura e salva o layout anterior pelo mesmo caminho, inclusive no processo de recuperação. A validação usa apenas `SDC_VALIDATE` e não grava mudanças.
- Versões anteriores aplicavam layouts temporários. Depois de atualizar, organize as telas e confirme novamente. Se a organização desejada já estiver ativa, **Aplicar ajustes** também a grava no Windows sem exigir uma edição artificial.
- A primeira alteração salva o layout original em `%LOCALAPPDATA%\ControleTelas\layout-original.json`. Esse backup não é substituído enquanto alguma tela original estiver desativada. Ao voltar para o conjunto original de telas, uma nova alteração atualiza o backup com o layout atual.
- O cadastro de monitores fica em `%LOCALAPPDATA%\ControleTelas\telas-conhecidas.json`, com a última configuração de cada tela e seu estado de HDR quando disponível, inclusive após fechar/reabrir o aplicativo. Instalações anteriores aproveitam o backup original para recuperar as telas já desativadas. Um monitor conectado que nunca teve uma configuração salva é detectado pelo driver e usa seu modo preferido, sendo posicionado à direita das telas conhecidas.
- Resolução, frequência, rotação e posições das telas restantes são fornecidas ao driver sem permitir que ele escolha outros modos. Se a tela principal for desativada, uma das restantes assume a origem do desktop. Se o driver não conseguir preservar esses modos, a alteração é recusada.
- Ao restaurar o layout original, ajustes de frequência feitos nas telas que continuaram ativas são preservados quando a resolução e a rotação continuam compatíveis. A reversão automática usa sempre o snapshot exato de antes da operação.
- Cada aplicação ou restauração usa uma confirmação de 20 segundos. Um processo separado tenta reverter se a interface travar ou encerrar: protege a chamada inicial ao driver por até 30 segundos e reinicia seu prazo de 30 segundos quando a mudança termina e a confirmação começa. Uma chamada ao driver que trave além desse prazo continua sujeita às limitações do próprio driver.
- A restauração exige que as telas salvas continuem conectadas e tenham a mesma identidade. O Windows dá outro identificador à placa de vídeo ao reiniciar o PC ou o driver; o app reencontra cada tela pelo modelo e pela saída e atualiza o layout antes de aplicar. Ligar uma tela em outra saída ainda impede a restauração. O aviso diz quais telas faltam e se alguma está em outra saída; o backup é mantido.
- Em caso de falha de reversão, o snapshot temporário e um arquivo `.error` ficam na mesma pasta do backup. Nenhuma ferramenta de software pode garantir recuperação se o driver ou o sistema inteiro travar.
- Não execute várias ferramentas de configuração de monitores ao mesmo tempo. Use o app em sessão local do Windows; a API pode recusar sessões remotas.
- Se necessário, recupere as telas em **Configurações → Sistema → Tela → Várias telas** ou usando **Win + P → Estender** (o Windows pode escolher outro layout).

O aplicativo permite escolher livremente o conjunto de monitores conectados que deve ficar ativo, mantendo pelo menos um. Layouts clonados são mantidos quando o modo salvo e a saída compartilhada permitem isso; o app não reorganiza livremente os monitores e não gerencia múltiplos perfis. A reativação tenta preservar os modos e as posições atuais das telas que já estavam ativas.

## Compilar e verificar

Requer o SDK .NET 10 para compilar e o .NET Desktop Runtime 10 para executar a distribuição padrão. O painel de monitores não precisa de administrador em uma sessão local comum com driver WDDM compatível. O Gestor de Telas tem a opção **Executar como administrador**, desligada por padrão, para alcançar janelas elevadas; veja [Administrador e privacidade](../README.md#administrador-e-privacidade).

Na raiz do repositório:

```powershell
dotnet build tests/ControleTelas.Tests/ControleTelas.Tests.csproj -c Release --artifacts-path artifacts/controle-telas -m:1
dotnet artifacts/controle-telas/bin/ControleTelas.Tests/release/ControleTelas.Tests.dll
```

Os testes executam sem alterar telas. Cobrem layout binário das estruturas Win32, seleção, proteção contra desativar todas as telas, permanência das telas desativadas na lista, reativação individual, troca de telas mantendo a mesma contagem, reutilização de saídas da GPU, clonagem, origem do desktop, persistência, identidade dos monitores, frequência física versus virtual, preservação de novos Hz na restauração, comando de inicialização e cancelamento da reversão após confirmação.

Os testes de ajustes também cobrem frequências fracionárias, rejeição de modos não anunciados, orientação em retrato, mudança de tela principal, edição apenas de HDR, distinção HDR/WCG, recuperação do HDR salvo, detecção de alterações externas, sobreposição de telas e encaixe do mapa.

A suíte também verifica a preservação de Hz alterados externamente ao editar somente a resolução, o descarte dos metadados temporários ao salvar backups e a reutilização dos controles do mapa durante 1.000 movimentos sem invalidar o layout WPF. Se a combinação da resolução editada com a frequência atual não estiver disponível, o app pede uma revisão em **Atualizar**.

Para consultar o driver e validar o layout atual sem aplicá-lo:

```powershell
dotnet run --project src/ControleTelas -c Release -- --diagnose .\diagnostico.json
```

O modo de diagnóstico usa `SDC_VALIDATE`, nunca `SDC_APPLY`. Valida o layout atual, a identidade das telas para restauração, a desativação de cada tela ativa e a reativação de cada tela conectada desativada. Também verifica a detecção por saída sem usar o cadastro salvo e a ativação de todas as telas conectadas. Os testes automatizados e esse diagnóstico não substituem uma verificação física de desativação/restauração no seu conjunto de monitores.

Para conferir a restauração depois de um reinício sem aplicar nada, `ControleTelas.Tests.dll --restore-live` simula a troca de identificador nas telas atuais e pede ao driver que valide o resultado; depois faz o mesmo com as telas do layout salvo que estiverem conectadas.

Para consultar modos DXGI/HDR e validar um modo alternativo sem aplicar mudanças:

```powershell
dotnet run --project src/ControleTelas -c Release -- --diagnose-settings .\ajustes-driver.json
```

A inicialização com o Windows é ligada pela opção **Iniciar com o Windows** da aba, que registra o executável do Gestor de Telas com `--tray`.

## Referências técnicas

- [SetDisplayConfig — Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig)
- [QueryDisplayConfig — Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-querydisplayconfig)
- [DISPLAYCONFIG_MODE_INFO — Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_mode_info)
- [DISPLAYCONFIG_TARGET_PREFERRED_MODE — Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/wingdi/ns-wingdi-displayconfig_target_preferred_mode)
- [IDXGIOutput::GetDisplayModeList — Microsoft Learn](https://learn.microsoft.com/en-us/windows/win32/api/dxgi/nf-dxgi-idxgioutput-getdisplaymodelist)
- [Estruturas de cor avançada e HDR — Windows SDK / Microsoft](https://github.com/microsoft/win32metadata/blob/main/generation/WinSDK/RecompiledIdlHeaders/um/wingdi.h)
- [Desempenho de layout e transformações no WPF — Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/optimizing-performance-layout-and-design)
