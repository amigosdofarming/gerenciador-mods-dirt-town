# Gerenciador de Mods do Dirt Town — Amigos do Farming

Programa para Windows que organiza os mods do **Dirt Town** (Skyturns, Steam):

- mostra os mods instalados com foto, autor, versão e tipo (oficial, Mod Loader ou Oficina da Steam);
- instala arrastando zips ou pastas para a janela;
- desinstala sem apagar nada (vai para `backup_mods`) e restaura depois;
- liga e desliga mods sem desinstalar;
- marca se cada mod funciona no multiplayer e tem o botão **Modo multiplayer**;
- cria um **pacote para o amigo** com os seus mods, o Dirt Town Mod Loader e a lista de tudo que precisa.

## Baixar

Vá em **[Releases](../../releases)** e baixe o zip mais novo. Não precisa de conta.

## Como usar (amigo que vai jogar junto)

1. Abra a [coleção da Oficina do Amigos do Farming](https://steamcommunity.com/sharedfiles/filedetails/?id=3858290815) e clique em **Inscrever-se em todos**.
2. Feche o Dirt Town.
3. Baixe o pacote em **Releases** e extraia numa pasta.
4. Abra a pasta `Gerenciador` e dê dois cliques em `Gerenciador_Mods_Dirt_Town.exe`.
   Se o Windows avisar, clique em *Mais informações > Executar assim mesmo* (o programa não tem assinatura digital paga).
5. Arraste o **próprio zip** do pacote para a janela e clique em **Fazer agora**.

O jogo tem que estar na mesma versão nos dois PCs. Os mods oficiais de quem hospeda chegam sozinhos na hora de entrar (*download and join*).

## Montar a partir do código

O programa é um arquivo só de C#, montado com o compilador que já vem no Windows (.NET Framework 4):

1. Baixe `Gerenciador_Mods_Dirt_Town.cs` e `Montar_Gerenciador.bat` (e `icone.ico`, se quiser o ícone) numa mesma pasta.
2. Dê dois cliques em `Montar_Gerenciador.bat`. Ele cria o `Gerenciador_Mods_Dirt_Town.exe`.

## Cuidados que o programa toma

- Nunca apaga um mod: o que sai vai para `AppData\Roaming\Dirt Town\backup_mods\<data e hora>`.
- Mostra antes o que vai mudar; se algo der errado no meio, desfaz.
- Com o jogo aberto, não muda nada.
- Não mexe nos saves.
- Só instala um `version.dll` (Mod Loader) quando ele vem num pacote feito pelo próprio Gerenciador.
- Tudo fica anotado em `AppData\Roaming\Dirt Town\gerenciador_mods\registro.txt`.

## Créditos e licenças

- Feito pelo **Amigos do Farming**.
- **Dirt Town Mod Loader**, de veilednet — licença MIT. O pacote leva o `version.dll` com o arquivo de licença.
- **Dear ImGui** (usado dentro do Mod Loader), de Omar Cornut — licença MIT.
- Mods de outros autores **não** vão no pacote: a lista aponta para as páginas oficiais deles (Oficina da Steam ou Nexus).
- Dirt Town é da Skyturns. Este programa não é oficial.
