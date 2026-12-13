# CNC Studio – överlämning

Den här filen ligger i repot och följer med via git till alla datorer. Läs den först i en ny session. **Uppdatera den i samma commit som varje ändring**, så att den alltid stämmer med `main`.

## Läget just nu
- **Version:** 0.9.115 på `main`. Senast ritas det laddade programmet förenklat i maskinvyn och 3D-vyn (`PathDisplay.Simplify`), så att knapparna svarar med stora program laddade. Före det känner Synkmapp igen en undermapp vald för djupt och föreslår den rätta (`AppStorage.EnclosingDataFolder`, varning på startskärmen), och projektlistan tål en oläslig undermapp och tittar efter igen. Innan dess skickas raderna till GRBL från en egen tråd och körvyerna ritas om mer sällan med stora program (hackig körning i 0.9.112), 3D-finfräsningen fick restfräsning (`RestMachining`, `Carve3DToolpaths.RestLeft`, `CamPlanner.RestSource`), maskinstyrningen visar matning och spindelvarv just nu, och Körning visar tid kvar (`JobClock`). Före det (0.9.112) fick 3D-vyn visa smala upphöjda detaljer i det simulerade materialet (`StockHeightMap.Thinned`). Före det (0.9.111) fick 3D-grovfräsningen ta ett område i taget utan lyft mellan raderna (`AddRuns` i `Carve3DToolpaths.cs`). Före det (0.9.110) kom valet *Bara modellen* för 3D-fräsning (`CamOperation.ModelOnly`, `Heightmap.BuildWithin`, `Carve3DToolpaths.OutlineMargin`). Före det (0.9.109) fick konturer på en 3D-modell följa modellens ytterkant (`ModelOutline.cs`, `CamGeometryChecks.CutOutline`) i stället för rutan. `CamGeometryChecks.Outline` är fortfarande rutan, eftersom 3D-fräsningen rensar hela den. Före det (0.9.108) kunde en form få hur många operationer som helst. `CamOperation.Id` är operationens identitet, och cache, dolda operationer, flikar och markering går på den, inte på `ShapeId`. Listan i Fräsning ligger i `MainWindow.Operations.cs`. `CamSecondPass.Split` delar upp äldre projekt och mallar med andra fräs eller fasning i egna operationer, `CamSecondPass.Expand` kopplar ihop dem som bygger på varandra, och `GCodeGenerator.Programs` bestämmer vilka operationer som hamnar i vilket program. `SecondTool…`- och `Chamfer…Enabled`-fälten finns kvar bara för äldre filer. Före det (0.9.107) blev CAM en egen arbetsyta igen (`SetWorkspace` i `MainWindow.xaml.cs`): Design har Rita och Egenskaper, CAM har Fräsning, Jobb och körbanorna. `DrawingLocked()` stoppar kommandon som ändrar ritningen i CAM. Nya sådana kommandon ska anropa den. Före det (0.9.106) fick andra fräsen och fasningen egna värden för matning, nedmatning och varvtal, och Byt material uppdaterar alla operationens fräsar (`ToolLibrary.ApplyCuttingData`). Före det (0.9.105) sattes musens knappar i 3D-vyn uttryckligen (`UseDefaultGestures="False"` + `InputBindings` i `View3DPanel.xaml`): motorns standard gav zoom på mittenknappen. Före det (0.9.104) byttes 3D-vyns grafikmotor till `HelixToolkit.Wpf.SharpDX` 3.1.2 (DirectX 11, `hx:Viewport3DX`, D3DImage – `EnableSwapChainRendering="False"` så att WPF-panelerna kan ligga ovanpå). `View3DPanel` har samma publika metoder som förut; alla lager ligger i `Scene.Items` från start och tänds/släcks med `Visibility`. Två fallgropar: (1) `Scene.ZoomExtents` innan vyn har storlek ger NaN-kamera och ingenting ritas, inte ens kuben – därför egen `Fit` (FieldOfView är vertikal i den här motorn) som väntar på `SizeChanged`; (2) 2D-`Viewport` under 3D-vyn måste döljas (`Set3D` i `MainWindow.View3D.cs`), annars ritas hela 2D-ritningen om vid varje 3D-bild (≈ 5 bilder/s). Mätt: 3D Test 27 → 60, Zelda 3–4 → 60 bilder/s. Körning med framsteg/live-material är inte provad med nya motorn. Före det (0.9.103) lades Exportera G-code… även i Arkiv-menyn. Före det (0.9.102) tillkom att Z-nollning för hand sätter `_tableZReference` (fräsen visas på materialet) och rutan/knappen *Flytta materialet till nollpunkten* (`MainWindow.ZeroMatch.cs`, jämför WCO med `Stock` + `FromWork(0,0)`). Före det (0.9.101) fick 3D-finfräsningen hoppa över ytor i nivå med materialet (`AddBelowSurface` i `Carve3DToolpaths`: delar sicksacken där sträckan på ytan är minst 15 mm längre än vägen rakt över, `LiftWorthMm`); 3D Test 11 → 8 min. Före det (0.9.100) rättades att Stopp krävde ny homing: `JobRunner.StopAsync(beforeReset)` säger om maskinen stod still, och `_cleanResetPending` i `MainWindow` gör att GRBL:s välkomstrad efter den resetten inte nollställer `_homedThisSession`. Text efter Stopp: "Stoppad vid rad X av Y". Provat med demomaskinen. Före det (0.9.99) tillkom en tydlig paus vid M0 (statusrad, egen ruta med Fortsätt, varvtal från programmets PAUS-kommentar: `ShowPauseWindow`/`PauseText` i `MainWindow.Notify.cs`), provat i appen. Före det (0.9.98) tillkom lila färg för matning i luften i 3D (`_airFeed` i `View3DPanel`, delad vid Z 0), provat i appen. Före det (0.9.97) tillkom att synkmappen speglas till `Dokument\CNC Studio` vid start (allt, i bakgrunden) och stängning (Verktyg/Material/Inställningar): `AppStorage.MirrorToLocal`; en session utan synkmapp märks (`utan-synkmapp.txt` i %APPDATA%\CNCStudio) och nästa start med synkmapp frågar om ändringarna ska till synkmappen (`OfferOfflineChanges`). Före det (0.9.96) rättades att `AppStorage.ActiveSyncFolder` frågade Google Drive vid varje åtkomst och tyst bytte till `Dokument\CNC Studio` när Drive inte svarade; nu bestäms den en gång per session. Dokument-mappen på BJÖRNENS-TRÄ har gamla provmakron (*Prov efter klart* med X-650) och en äldre verktygslista; synkmappens filer är de som gäller. Före det (0.9.95) tillkom *Dölj materialet i vyn* (`HideStockBox`, `_hideStockInView`, `View3DPanel.HideStock`), inte provat i appen ännu. Före det (0.9.94) tillkom kryssrutor i Jobb-trädet (`_hiddenOps`, `ViewToggle`, `ViewReport` i `MainWindow.CamTree.cs`: bara vyerna filtreras) och kraschen vid klick på programrader rättades (`_selectingFromTree`: trädet ändras inte under sitt eget klick). Före det (0.9.93) rättades att körbanorna inte räknades om när vinkeln (eller grovfräsningens tillägg, planfräsningens överhäng/riktning) ändrades: de saknades i `CamPlanner.Fingerprint`. **Ny inställning på `CamOperation` som påverkar banan måste in i `Fingerprint`.** Före det (0.9.92) tillkom att Fräsning visar vilken del av operationen en trädrad i Jobb är (`ShowCamPart` i `MainWindow.CamTree.cs`: etikett + markerad andra fräs/fasning). Före det (0.9.91) rättades en krasch (stack overflow): `SyncTreeSelection` i `MainWindow.CamTree.cs` markerade alla trädrader för samma form (3D grov + fin), och raderna tog fokus från varandra. Nu markeras bara en rad. IME-avstängningen från 0.9.90 är borttagen (fel gissning). Stackspår syns om felsökningsversionen startas med stderr omdirigerad; publicerade versioner lämnar en dump i `%LOCALAPPDATA%\CrashDumps`.
- **Tester:** 869, alla gröna. Bygget har inga varningar.
- **Senaste fristående bygge:** `Programversioner\CNC Studio 0.9.114` i synkmappen.
- **Inte provkört på riktig maskin:** 3D-jobbet "Zelda relief i ek". Det är kontrollerat mot den riktiga maskinens $$ och mot simulerad GRBL (se 0.9.84 i README).

## Projektet
- **CNC Studio** är ett eget CAM- och styrprogram för en GRBL-fräs, en X-Carve 500 med 500 × 500 × 100 mm. Repo: `bthwoodwork/CNCStudio`.
- **Teknik:** .NET 8 WPF med Clipper2, AvalonDock och HelixToolkit (3D-vyn: HelixToolkit.Wpf.SharpDX).
  - `src/CNCStudio.Core`: logik, testad.
  - `src/CNCStudio.Desktop`: gränssnittet.
  - `tests/CNCStudio.Core.Tests`: testerna.
- **Bygg:** `dotnet build src/CNCStudio.Desktop`. Om appen är igång är `bin` låst, och då byggs den till en egen mapp med `-o <mapp>`.
- **Testa:** `dotnet test tests/CNCStudio.Core.Tests`
- **Fristående bygge:** `powershell -ExecutionPolicy Bypass -File tools\publish.ps1`. Det ger `CNC Studio.exe` och `Installera.txt` i `<synkmappen>\Programversioner\CNC Studio <version>`. En version som redan finns skrivs aldrig över.
- **Versionshistorik:** varje version har en sektion i `README.md`, och manualen ligger i `src/CNCStudio.Desktop/Help/Manual.md` (Hjälp → Manual).
- **Kommunikation:** på svenska. Inga hänvisningar till andra program, varken i kod, README eller Miro.

## Arbetsflöde per ändring
1. `git pull` på `main`. Arbetet görs på två datorer.
2. Höj versionen på tre ställen:
   - `AppTitle` i `src/CNCStudio.Desktop/MainWindow.Cam.cs`
   - `Generator` i `src/CNCStudio.Core/GCode/GCodeGenerator.cs`
   - `Title` i `src/CNCStudio.Desktop/MainWindow.xaml`
3. `README.md`: rubriken `(senaste: 0.9.x)` och en ny sektion `## 0.9.x – …` överst bland versionerna.
4. Manualen `src/CNCStudio.Desktop/Help/Manual.md`.
5. Den här filen: *Läget just nu* och, om något är kvar att göra, *Att titta på*.
6. Commita och pusha direkt till `main`, utan gren, PR eller merge. Fråga inte om det.
7. Markera lappen i Miro som grön, om ändringen har en lapp. Tavla: https://miro.com/app/board/uXjVEQi7CBs=
   - fill `#eaf9ef`, stroke `#2dc75c`
   - text "✓ Klart i 0.9.x (ej provat i Windows): …"

## Datorerna
- **Synkmapp:** `J:\Min enhet\Woodwork Main\CNC\CNCStudio` i Google Drive, inställd under Arkiv → Synkmapp. Där ligger Projekt, Verktyg, Material, Inställningar (maskinprofiler och makron) och Programversioner. Loggar och autosparningar stannar på varje dator.
- **Git:** båda datorerna pushar direkt till `main`, så kör alltid `git pull` först.
- **Datorn BJÖRNENS-TRÄ:**
  - Repot ligger i `E:\Common Dev\CNCStudio`.
  - Git-identiteten är satt globalt till `bthwoodwork`.
  - gh är installerat och inloggat (`C:\Program Files\GitHub CLI\gh.exe`).
  - Vid skärmstyrning ligger Claude-appens fönster över högra delen av huvudskärmen, ungefär x 2892–3428 och y 20–748 i fysiska pixlar. Det syns inte i skärmbilderna, så flytta CNC Studio till vänster om det.

## Projektet "Zelda relief i ek"
- **Fil:** `<synkmappen>\Projekt\Zelda relief i ek.cncstudio.json`. STL-filen `Examples/Zelda_relief_4-stl.stl` är inte incheckad.
- **Material och relief:** ek 300 × 370 × 18 mm. Reliefen är 240 × 294,5 mm och 8 mm djup, mitt på skivan.
- **Program 1:** grovfräsning med 6 mm rak fräs i 3 nivåer, 2,4 mm stegning och 0,5 mm kvar. Cirka 63 min.
- **Program 2:** finfräsning med "Konisk spiralfräs R0,4 5,5°" (Ø0,8x25/70, S=6, 11° spetsvinkel) och 0,15 mm stegning. Cirka 5 h 50 min.
- **Skärdata:** inga för ek. Standardvärdena gäller, 1500 / 400 mm/min och 18 000 varv/min. Prova på en spillbit först.

## Att titta på (inte åtgärdat)
- **Att göra: kanter i 3D-modellen som fräsområde.** Ta fram kanter ur höjdkartan: där modellen lämnar materialytan (t.ex. skålens överkant) och skarpa veck. Visa dem på en markerad 3D-modell i Design, lys upp den kant musen är över och låt ett klick göra den till operationens fräsområde. Välj innanför, utanför eller hela modellen i Fräsning. Fräsen får gå en fräsradie utanför kanten som standard. Fräsområdet måste med i CamPlanner.Fingerprint. Prova på 3D Test (skålen) och Zelda (många veck).
- **Slitage och egen fräs:** körtid räknas bara när operationens fräs finns i biblioteket med exakt samma namn, och inget i appen visar när den inte gör det.
- **Körtid i paus:** körtiden räknas från start, så tiden i en M0-paus kommer med.
- **Återinläsning av DXF:** ramen hamnar 10 mm in, så appen varnar för att geometri ligger utanför materialet.
- **Höjdkartans upplösning:** cellen är kortaste sidan / 600 (`Heightmap.CellFor`), cirka 0,4 mm för reliefen. Det sätter en gräns för detaljerna med en fin spets.
- **Skaftet räknas inte i 3D-fräsningen:** konen antas fortsätta uppåt. Det spelar ingen roll för grunda reliefer.
- **Radiefräsarna med styrlager** ligger som raka fräsar under "Radiefräsar", eftersom det inte finns någon radiefräsform. De ska inte användas för körbanor.
- **Installera.txt** säger "från git-taggen v<version>", men inga taggar skapas.
- **Simuleringen och en extern fil utan material:** efter stängning visar 3D-vyn orört material, eftersom projektet inte har egna körbanor. Informationsraden i 3D-panelen kan stå kvar med "Under körning …" tills vyn byggs om.

## Kvar på listorna i Miro
- **Förslag:** allt är klart.
- **Kanske senare:**
  - Höjdkarta och autonivellering (kräver en 3D-touchprob).
  - AI-assistent för 2D och 3D från en prompt (bara parkerad, ska inte byggas nu).
