# EzChat

Chat para a rede interna, com criptografia de ponta a ponta e janelas que não aparecem em capturas de tela.
Um único `.exe` nativo, com o .NET embutido. Não há servidor: os computadores falam direto entre si.

## Usar

1. Copie `dist\EzChat.exe` para cada PC (Windows 10 2004 ou mais novo, 64 bits) e abra.
2. Informe seu nome. Se o Firewall do Windows perguntar, permita em **redes privadas**.
3. Quem está com o EzChat aberto aparece em "Outras pessoas na rede". Dois cliques abrem a conversa;
   ao enviar a primeira mensagem, a pessoa entra nos seus contatos.
4. Clique em **Verificar** e compare o código com a pessoa, pessoalmente ou por telefone.

Fechar a janela deixa o programa perto do relógio, recebendo mensagens. Para encerrar: Sistema > Sair.
O ícone ali ganha um ponto vermelho quando há algo não lido. As notificações do Windows vêm desligadas,
porque aparecem em capturas de tela; para ligar, marque Sistema > Mostrar notificações do Windows.
Mensagens para quem está off-line ficam guardadas no seu PC e seguem quando os dois estiverem abertos.

### Comandos

Digite na conversa: `/ajuda`, `/pong`, `/recorde` ou `/verificar`. Para enviar um texto que começa com barra, use `//`.

`/pong` convida a pessoa para uma partida em outra janela. Mouse, setas ou W/S movem a raquete, e ganha quem fizer 7 pontos.
O recorde é a maior troca de bola com cada contato. Os dois precisam da versão 0.2.0 ou mais nova.

### Atualizar um PC que já tem o EzChat

Com o EzChat antigo aberto, abra o `EzChat.exe` novo (de um pen drive ou pasta compartilhada) e clique em **Atualizar**.
Ele troca o programa no mesmo lugar e reabre. Nome, contatos e conversas continuam.
A partir da 0.2.0, funciona também com o antigo fechado.

### Navegador protegido

Sistema > Navegador protegido abre páginas em uma janela que não aparece em capturas. Usa o Edge WebView2 do próprio
Windows (já vem no 11; em alguns PCs com Windows 10 precisa ser instalado). Digite um endereço ou uma busca.
Páginas não podem usar câmera, microfone, localização nem notificações. O login fica salvo em `%LOCALAPPDATA%\EzChat\navegador`.
Diálogos do próprio Windows, como o de escolher um arquivo para enviar, não são protegidos.

### Corrigir hora

Sistema > Corrigir hora muda o relógio do Windows para 19h. Clicar de novo volta para a hora original mais o tempo que passou.
O Windows pede confirmação de administrador no primeiro uso a cada vez que o EzChat é aberto.
Fechar o EzChat **não** desfaz a mudança: a opção continua marcada e pode ser desfeita depois, até após reiniciar o PC.
Enquanto a hora está mudada, as mensagens enviadas e os outros programas também usam a hora alterada.

### Alguém não aparece

A busca usa UDP 48800 (broadcast) e a conversa usa TCP 48801. Se o aviso do firewall foi recusado,
rode uma vez em um PowerShell **como administrador**, ajustando o caminho:

```powershell
New-NetFirewallRule -DisplayName EzChat -Direction Inbound -Action Allow -Program "C:\EzChat\EzChat.exe" -Profile Private,Domain -RemoteAddress LocalSubnet
```

Entre sub-redes ou VLANs diferentes o broadcast não passa: use Sistema > Conectar por endereço IP
(e troque `LocalSubnet` pela faixa da outra rede). Wi-Fi com "isolamento de clientes" impede a conexão.

## Segurança

| Item | Como é feito |
|---|---|
| Identidade | ECDSA P-256, criada em cada PC no primeiro uso |
| Conexão | ECDH P-256 com chaves descartáveis, HKDF-SHA256, AES-256-GCM; sigilo futuro por conexão |
| No disco | Histórico e contatos em AES-256-GCM; chaves protegidas pelo DPAPI da conta do Windows |
| Captura | `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` em toda janela, diálogo e menu; se o Windows recusar, o conteúdo é ocultado |
| Rede | Só aceita endereços privados (10.x, 172.16-31.x, 192.168.x, 169.254.x) |

O que isso **não** cobre:

- Foto da tela com o celular, ou um programa malicioso rodando no próprio PC.
- Antes de verificar o código, um intermediário na rede ou alguém usando o nome de um colega. Por isso a verificação importa.
- Metadados: quem observa a rede vê que dois PCs conversam, só não vê o conteúdo nem os nomes.
- O protocolo é próprio, feito com algoritmos padrão, e não passou por auditoria externa.

Em suporte remoto (AnyDesk, TeamViewer), quem acessa não vai enxergar o EzChat. É o efeito esperado.

Os dados ficam em `%LOCALAPPDATA%\EzChat`. Apagar essa pasta cria outra identidade, e os colegas verão um contato novo.

## Desenvolver

Para a atualização ser oferecida, aumente `<Version>` em `src/EzChat/EzChat.csproj` antes de publicar.
A versão atual fica em `dist`, e a anterior é guardada em `dist\<versão>`.

```powershell
dotnet test
```

```powershell
powershell -ExecutionPolicy Bypass -File publicar.ps1
```

### Lançar uma versão no GitHub

Aumente `<Version>` no `EzChat.csproj`, faça o commit e envie a tag com o mesmo número. O GitHub testa, compila e anexa o `EzChat.exe` à Release:

```powershell
git tag v0.3.0
```

```powershell
git push origin main v0.3.0
```

`EzChat.exe --perfil teste` abre um segundo usuário no mesmo PC.
Em compilações Debug, `EZCHAT_DEBUG_ALLOW_CAPTURE=1` desliga a proteção para fotografar a interface; isso não existe na Release.
