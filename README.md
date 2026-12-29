# PS5_Duplicate_Finder

[English user guide](USER-GUIDE.txt) · [Licence MIT](LICENSE)

PS5_Duplicate_Finder repère les copies d’un jeu ou d’une application sur une PS5 et indique quel dossier est lié à l’écran d’accueil. L’application fonctionne sous Windows x64 avec [PS5Upload](https://github.com/phantomptr/ps5upload). Elle accède à la console **en lecture seule**.

![Exemple avec deux copies d’Orbit Lab. La ligne rouge indique le doublon et la ligne Keep montre le dossier lié à l’écran d’accueil.](preview.png)

*Les titres, les chemins et l’adresse de cet aperçu sont fictifs.*

## Première analyse

1. Installez le [runtime .NET Desktop 9 pour Windows x64](https://dotnet.microsoft.com/download/dotnet/9.0). Si vous partez des sources, suivez les [étapes de compilation](#compiler-sous-windows-x64).
2. Ouvrez PS5Upload sur le même PC et connectez votre console.
3. Lancez `PS5_Duplicate_Finder.exe`. Si PS5Upload connaît une seule console avec une adresse IPv4 privée, l’analyse démarre automatiquement. Sinon, ouvrez **Options**, entrez l’adresse affichée par PS5Upload et cliquez sur **Apply and scan**.
4. Ouvrez **Duplicates** et sélectionnez une ligne rouge. Le premier chemin indique la copie détectée. La ligne **Keep** indique le dossier utilisé par l’écran d’accueil.

L’interface est en anglais. **F5** relance l’analyse, **Échap** l’interrompt, **Ctrl+F** lance une recherche et **Ctrl+C** copie le chemin sélectionné dans la liste.

## Interpréter les résultats

| Vue | Ce qu’elle indique |
| --- | --- |
| **Duplicates** | Copies vérifiées par rapport à un unique dossier de référence lié à l’écran d’accueil. |
| **Home screen** | Titres enregistrés sur la console. Si le chemin est inconnu, l’application n’a pas pu confirmer l’emplacement. |
| **Review** | Dossiers incomplets, différents, sans lien confirmé ou en attente de comparaison. Vérifiez-les individuellement avant toute intervention. |

Pour confirmer un doublon, chaque fichier de la copie doit exister au même chemin relatif et avoir la même taille dans le dossier de référence. PS5Upload calcule les empreintes BLAKE3 des fichiers non vides sur la console. Le dossier de référence peut contenir des fichiers supplémentaires.

**Est. recoverable** additionne les tailles logiques des doublons vérifiés. L’espace réellement récupérable peut varier, notamment si des fichiers sont partagés. Les sauvegardes repérées, les transferts incomplets, les paquets et les images disque sont exclus de cette estimation.

## Périmètre et réglages

- L’analyse couvre les dossiers de jeux usuels sous `/data`, `/mnt/usbN` et `/mnt/extN`, ainsi que les chemins accessibles signalés par PS5Upload. Dans **Options**, vous pouvez ajouter un dossier, par exemple `/data/MyGames`.
- Pour une copie dépassant 512 Mio ou 400 fichiers, activez **Include large games in comparisons**. La comparaison peut ralentir les transferts.
- Un avertissement signale une analyse partielle si le parcours dépasse 5 000 dossiers ou 12 niveaux de profondeur.

## Confidentialité

L’application communique avec l’API locale de PS5Upload sur `127.0.0.1` (port `19113` par défaut). Les réglages saisis restent en mémoire pendant la session. La comparaison des fichiers se fait sans les télécharger sur le PC.

**CSV** exporte les lignes visibles, y compris l’adresse de la console, les titres et les chemins. Gardez vos exports, captures personnelles et journaux hors du dépôt. Pour partager une capture d’exemple, utilisez la commande `--preview` ci-dessous.

## Compiler sous Windows x64

Installez le [SDK .NET 9](https://dotnet.microsoft.com/download/dotnet/9.0) avec la prise en charge de WPF. Depuis la racine du dépôt, exécutez ces commandes dans PowerShell.

```powershell
dotnet publish .\src\PS5_Duplicate_Finder.csproj -c Release -o .\win-x64
Copy-Item -LiteralPath .\USER-GUIDE.txt, .\LICENSE -Destination .\win-x64
```

Le dossier `win-x64` contient l’exécutable `PS5_Duplicate_Finder.exe`, le guide et la licence. Le runtime .NET Desktop 9 doit être installé sur le PC qui exécute l’application.

## Tester sans console

```powershell
dotnet run --project .\src\PS5_Duplicate_Finder.csproj -c Debug -- --test .\checks
Get-Content .\checks\checks.txt
dotnet run --project .\src\PS5_Duplicate_Finder.csproj -c Debug -- --preview .\checks
Get-Content .\checks\checks.txt
```

Chaque commande de test écrit `PASS` dans `checks/checks.txt` en cas de succès. La seconde vérifie aussi les filtres de la fenêtre et produit `checks/preview.png` à partir de données fictives. Ces commandes sont réservées à la configuration Debug.

## Licence

Le code de PS5_Duplicate_Finder est distribué sous [licence MIT](LICENSE). PS5Upload est une application distincte.
