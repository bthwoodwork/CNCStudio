# Välkommen till CNC Studio

CNC Studio är ritprogram, CAM och maskinstyrning i ett: du ritar det du vill fräsa, väljer hur varje form ska fräsas och kör programmet på maskinen – utan att byta program. Det är byggt för GRBL 1.1-maskiner som X-Carve.

Programmet har tre arbetsytor, som flikar längst upp till höger:

- **Design (F1)** – rita och placera materialet.
- **CAM (F2)** – välj hur varje form ska fräsas, kontrollera jobbet och exportera G-code.
- **Maskin (F3)** – anslut, nolla, jogga, proba och kör program.

Den markerade formen följer med mellan Design och CAM: rita den, tryck **F2** och ställ in fräsningen. **F4** växlar mellan 2D och 3D.

Den här manualen beskriver arbetsgången från ritning till färdig detalj. Använd innehållsförteckningen till vänster, eller sök med rutan ovanför texten.

**Säkerhet först:** CNC Studio stoppar export och körning när något inte är kontrollerat – men programmet vet inte allt. Kontrollera alltid fastspänningar, fräs och nollpunkt, ha handen nära STOPP och kör gärna nya program i luften första gången.

# Kom igång

## Första gången med en ny maskin

1. Välj **Maskin → Maskiner…** och lägg upp din maskin (eller använd den som finns). Varje maskin har egna inställningar, $$-kopior, kalibrering, platser och logg.
2. Kör **Maskin → Första test mot maskinen…**. Testet leder dig steg för steg: anslutning, läsning av $$ (med säkerhetskopia), brytartest, axelriktning, homing, jogg, en luftkörning och paus/STOPP.
3. Ställ in **Maskininställningar…**: arbetsområde ($130/$131/$132), hemhörn (där X/Y-brytarna sitter), marginal till gränslägena och om spindeln styrs av GRBL eller för hand.

När du ansluter jämförs maskinens $$ med den valda maskinens profil. Bara om de skiljer sig får du välja: ta maskinens värden till profilen, skriva profilens arbetsyta till maskinen, eller låta det vara. Väljer du maskinens värden sparas de i maskinens profil, och frågan kommer inte igen. Ett projekt använder alltid maskinens sparade profil, även om det sparades med en äldre kopia.

Utan maskin kan du öva med porten **DEMO (simulerad maskin)** – den beter sig som en riktig GRBL, med brytare, probplatta och till och med strömavbrott. Demomaskinen är en X-Carve 500: 500 × 500 mm arbetsyta och 100 mm Z, med hemhörnet fram till vänster. Under **Maskin → Demomaskinen – brytare och ström…** trycker du demomaskinens X-, Y- och Z-brytare för hand och slår av och på strömmen. En brytare som ändras ger larm (ALARM:1) när hårda gränser är på, och då behövs Återställ. Efter ett strömavbrott räknar maskinen från 0 och är låst tills homing.

Demomaskinens bord ligger 70 mm under Z-brytaren (MPos Z −70 efter homing), och materialet ligger på bordet med projektets tjocklek. Med 18 mm material är materialytan alltså på MPos Z −52. Rutan *Bord och material* i demopanelen visar hur långt fräsens spets står över materialet. Jogga ned tills panelen säger att spetsen nuddar materialet och nolla Z där, eller proba med den automatiska probplattan. Sedan kan du köra eller simulera programmet som på den riktiga maskinen.

## Arbetsgången i korthet

1. **Material:** ange bredd, höjd och tjocklek under *Projekt och material* och klicka *Lägg till material*.
2. **Rita** former eller importera SVG/DXF.
3. **CAM (F2):** markera en form och välj bearbetning, fräs och djup i panelen *Fräsning*. Klicka *Spara CAM*. Ska formen fräsas med flera fräsar: *＋ Lägg till* en operation för var och en.
4. **Kontrollera** i *Jobb*-panelen och i 3D-vyn.
5. **Maskin:** anslut, homa, nolla X/Y och Z (eller proba), *Ladda från projektet*, *Starta*.

## Fönster och paneler

Panelerna kan dras, dockas, flytas ut och döljas. **Visa**-menyn tar fram en dold panel, och **Visa → Återställ fönsterlayout** lägger tillbaka allt som från början.

Statusraden längst ned visar vad som händer och vad nästa steg är. Läs den när du är osäker.

**Fält:** när du klickar eller tabbar till ett fält markeras hela texten, så du kan skriva det nya värdet direkt. Vill du ändra en del av texten klickar du en gång till, så hamnar markören där du klickar. Flerradiga fält, till exempel kod och anteckningar, fungerar som vanligt.

# Projekt och filer

## Spara och öppna

- **Arkiv → Nytt / Öppna / Spara / Spara som.** Projekt sparas som `namn.cncstudio.json`. Skriver du bara ett namn läggs ändelsen till automatiskt.
- Startsidan visar de senaste projekten i Projekt-mappen.
- **Arkiv → Synkmapp (Google Drive)…** lägger projekt, verktyg, material, maskinprofiler och loggar i en mapp som synkas mellan datorer. Välj mappen som har Projekt, Verktyg, Material och Inställningar i sig, till exempel `CNCStudio`, inte någon av mapparna i den. Väljer du en av dem föreslår programmet den rätta, och startskärmen varnar om valet redan är fel.

## Autospara och osparade ändringar

- Har projektet osparade ändringar sparas en kopia varje minut i en egen mapp på datorn (aldrig över projektfilen).
- Om CNC Studio kraschar, strömmen går eller datorn stängs av med osparat arbete frågar programmet vid nästa start om projektet ska **återställas**. Det öppnas då med ändringarna – spara (Ctrl+S) för att behålla dem.
- Vid **Stäng**, **Nytt** och **Öppna** frågar programmet om osparade ändringar ska sparas.

## Ångra

**Ctrl+Z** ångrar och **Ctrl+Y** gör om – det gäller ritning, CAM-inställningar, materialets placering och fastspänningar.

# Design: rita

## Ritverktygen

Verktygslisten till vänster (och menyn **Rita**):

- **Markera** – klicka, Ctrl+klick för flera, eller dra en ruta. Dra åt höger = bara det som ligger helt innanför, åt vänster = allt rutan nuddar.
- **Rektangel**, **Ellips**, **Linje** (polylinje – dubbelklicka eller klicka på startpunkten för att avsluta).
- **Text** – typsnitt, storlek och stil. Dubbelklicka på en text för att ändra den.
- **Figurer** – stjärna, hjärta, polygon och andra färdiga former.
- **Låda** – en låda med fingerskarvar: ange längd, bredd och höjd (ytter- eller innermått), ungefärlig fingerbredd, spel för lim och om den ska ha botten. Sidorna och botten läggs ut på materialet som en grupp, var och en med utskärning, hållflikar och dogbones, med den valda fräsens skärdata. Fingrarna går omlott så att varje hörn hör till en del.
- **Bild** – gör en bild (foto, logga, skiss) till vektorer.
- **3D** – en 3D-modell från STL som fräses i 3D.
- **Importera** – SVG och DXF.
- **Exportera ritning** (Arkiv → Exportera ritning (SVG / DXF)…) – sparar designen som vektorfil i millimeter. Formerna placeras som på materialet.
  - **Lager:** varje sorts bearbetning får ett eget lager, till exempel utskärning, ficka och V-carve. Former utan bearbetning hamnar i *Ingen bearbetning*. Materialets kontur kommer med när hela ritningen exporteras.
  - **Markerade objekt:** är några objekt markerade får du välja om hela ritningen eller bara de markerade ska exporteras.
  - **Text och figurer** sparas som konturer, så att mottagaren inte behöver typsnitten.
  - **Koordinater:** i DXF räknas Y uppåt från materialets främre vänstra hörn, som på maskinen. SVG har Y nedåt, som i ritvyn.

Flera markerade former, eller en grupp som lådans delar, flyttas som en enhet. Når någon av dem materialets vänster- eller bakkant stannar hela markeringen där, så att delarna behåller sina avstånd.

**Exportera 3D (STL)** (Arkiv-menyn) gör de markerade delarna, eller alla om inget är markerat, till solida kroppar. Konturen reses till en tjocklek, normalt materialets. Det används till exempel för att 3D-skriva ut en låda från Låda med fingerskarvar.

**Exportera G-code** (Arkiv → Exportera G-code… eller CAM-menyn, Ctrl+E) sparar programmet som .nc-fil, en per fräs, efter samma kontroller som före en körning – för att köra det med ett annat GRBL-program. Ett enda program exporteras med högerklick på programraden i Jobb. Med fräsen styrd för hand pausar filen med M0 där fräsen ska startas.

- **Vad som blir delar:** former utan bearbetning, med utvändig utskärning eller med planfräsning. Former med invändig genomskärning blir hål i delen de ligger på. Fickor, gravyr, V-carve och borrhål tas inte med.
- **Som det fräses**, av från början: utan bocken blir delen som den är ritad, med skarpa hörn och utan dogbones, vilket är vad man vill ha vid 3D-utskrift. Med bocken blir delen som fräsen lämnar den, med dogbones och fräsens radie i innerhörnen.
- **En fil per del**, på från början: delarna sparas som *namn 1.stl*, *namn 2.stl* och så vidare. Utan bocken hamnar alla delar i en fil.
- **Placering:** måtten är i mm och delarna ligger som på materialet, med Y bakåt och Z uppåt.

Mått och läge för den markerade formen ändras exakt under **Egenskaper → Markerat objekt** (Tab eller Enter gäller).

**Snap på/av** styr om formerna fäster mot rutnätet. Rutnätets steg följer zoomen och visas i statusraden.

## Kombinera och ordna

- **Förena, Subtrahera, Skärning, XOR** – booleska operationer på markerade former.
- **Justera** och **Fördela** markerade former.
- **Offset** – en ny kontur ett visst avstånd utanför eller innanför.
- **Rutnät** – kopior i rader och kolumner.
- **Nesta** – lägger delarna tätt på materialet (nesting).
- **Gruppera** (Ctrl+G) håller ihop former som en enhet. **Avgruppera** (Ctrl+Shift+G) gör dem fristående igen. Det används till exempel för lådans delar, när en del ska flyttas eller vridas för sig.
- **Rotera 90°** (Objekt-menyn, Ctrl+R medurs, Ctrl+Shift+R moturs) vrider markeringen ett kvarts varv runt sin mitt, till exempel för att lägga en del längs fiberriktningen. En grupp vrids som en enhet. Handplacerade hållflikar följer med. En text blir konturer och kan sedan inte ändras som text. Hamnar delen utanför bak- eller vänsterkanten flyttas den in igen.
- **Högerklick på en form** öppnar en meny med rotera, avgruppera, gruppera, duplicera och ta bort.
- **Kontrollera vektorer** hittar öppna konturer, dubbletter och korsande linjer som ger problem vid fräsning.

## Navigera i vyn

Hjulet zoomar, mittenknappen panorerar, **F** anpassar vyn till materialet.

**Linjalerna** längs över- och vänsterkanten visar i Design och CAM arbetskoordinater: 0 (blå) är materialets nollpunkt, X0 Y0 i programmet, och Y växer bakåt som i G-coden. I Maskin mäter de bordet från hemhörnet – samma mått som under *Material på bordet*. **Visa → Linjal: material** och **Visa → Linjal: bord (arbetsytan)** tänder och släcker dem var för sig.

# Material och placering

## Materialet

Under **Egenskaper → Projekt och material**:

- **Bredd, höjd och tjocklek** i mm, och **materialtyp** (styr fräsarnas skärdata från biblioteket).
- **Nollpunkt X/Y (G54)** – materialets främre vänstra hörn eller mitten. Z0 är alltid materialets ovansida.

Utan material beräknas inga körbanor. Materialet visas som en solid skiva på maskinbordet, i 2D och i 3D.

## Materialet på maskinbordet

Var materialet ligger på bordet spelar roll: CNC Studio kontrollerar att banorna ryms i maskinen och går fria från fastspänningarna.

- **Klicka på materialet** (i 2D eller 3D) för att markera det – det får en streckad ram. **Dra** det sedan till rätt plats.
- Under **Material på bordet** väljer du med 3 × 3 rutor vilken punkt på materialet X/Y gäller (ett hörn, mitten av en kant eller mitten), och skriver in var den punkten ska ligga – mätt från hemhörnet. Enter flyttar materialet.
- **Lås materialet** så att det inte flyttas av misstag.

Materialet flyttas bara i Design. I CAM och Maskin står det still.

## Fastspänningar

Rita klämmor och block på bordet (**Maskin → Rita fastspänningsblock**, eller *Material och fastspänningar…*). Ange höjd över materialet och marginal. Fräsen planeras att lyfta över dem, och banor som kommer för nära stoppas.

# Fräsning (CAM)

## Arbetsytan CAM

Fliken **CAM** (F2) har panelen **Fräsning** till höger och **Jobb** under ritytan. Körbanorna och hållflikarna visas på ritytan här, men inte i Design.

I CAM kan du markera former men inte rita, flytta eller ta bort dem. Det gör du i Design (F1). **Högerklick på en form** kopierar, klistrar in eller tar bort dess CAM-inställningar.

## Välj bearbetning

Markera en form och välj i panelen **Fräsning**:

- **Utvändig kontur** – skär ut formen, fräsen går utanför linjen.
- **Invändig kontur** – fräsen går innanför linjen (hål, urtag).
- **Fickfräsning** – fräser bort allt innanför, varv för varv.
- **Borrning** – ett hål med fräsens diameter i formens mitt. Är formen en **cirkel som är större än fräsen** blir det **spiralborrning**: fräsen går runt i hålet och sjunker *Djup per varv* för varje varv, med rampens matning. Sist går den ett plant varv i botten och till hålets mitt innan den lyfter. Ett hål som är mer än dubbelt så stort som fräsen får flera spiraler inifrån och ut, så att ingen kärna blir kvar. Lutar spiralen mer än 10° visas en varning; minska då djupet per varv.
- **Planfräsning** – planar hela ytan rad för rad. Körs först.
- **V-carving** – V-fräs, djupare där formen är bredare, skarpa hörn. För text och skyltar.
- **Inlay-hane** – hanen i en V-carve inlay (se *Inlay*).
- **3D-grovfräsning och 3D-finfräsning** – en STL-modell fräses i rader, med en operation för varje fräs. Grovfräsningen går i nivåer och lämnar lite material på ytan. Finfräsningen följer ytan i ett sicksack och ska ligga efter grovfräsningen i listan. Lägg till flera finfräsningar om du vill gå från en grövre till en finare fräs. *3D-fräsning med en fräs* gör hela modellen i nivåer med samma fräs. Hur mycket grovfräsningen lämnar ställer du in i **Sparar till finfräsningen (mm)** (standard 0,5 mm, 0–5 mm). Finfräsningen fräser bara där modellen går under materialets ovansida. Plana ytor i nivå med materialet fräses inte – vill du plana materialet först, lägg en planfräsning före. Till finfräsningen passar en kulfräs eller en **konisk kulfräs** (tapered ball nose). Den koniska fräsens kon räknas med, så den skär inte in i branta väggar som är djupare än kulan. Finfräsningens **stegning (mm)** är avståndet mellan raderna. Mindre ger jämnare yta men längre tid, och tiden ungefär halveras när stegningen dubbleras. När en fräs väljs fylls 10 % av dess diameter i. För en kulfräs är 5–25 % av kulans diameter vanligt. **Dölj materialet i vyn** (under Projekt och material) visar bara ritningen och körbanorna: materialet blir en streckad kant i 2D och syns inte i 3D, och formerna ritas utan fyllning. Det gäller alla bearbetningar och ändrar inget i projektet. Kryssrutan på varje rad i panelen Jobb tänder och släcker operationens körbanor i 2D- och 3D-vyn. En programrad tänder och släcker alla sina operationer. Det påverkar bara vyn: släcker du finfräsningen ser du i 3D hur grovfräsningen lämnar materialet, men programmet fräser allt. **Radernas vinkel (°)**, under stegningen, styr riktningen på 3D-fräsningens rader mot X-axeln: 0 går längs X, 45 diagonalt och 90 längs Y. Varje operation har sin egen vinkel. Diagonala rader ger ofta en jämnare yta på kanter och detaljer som går längs X eller Y. Mellan grovfräsningens banor lyfter fräsen bara till 2 mm (höjden före nedmatning) över det högsta materialet kan vara på vägen. Den går i skärmatning till nästa bana och matar ner den korta biten, i stället för att lyfta till förflyttningshöjden. Förflyttningshöjden används bara när en fastspänning är i vägen. I 3D-banorna följer Z med X och Y i samma matning.
- **Skära ut en 3D-modell** – lägg till *Utvändig kontur* på modellen. Den följer modellens ytterkant sedd uppifrån, inte den fyrkantiga rutan, och körs sist. Djupet blir hela materialet, med hållflikar. Vill du ha en rektangulär del i stället: rita en rektangel runt modellen och lägg konturen på den.
- **Bara modellen, inte hela rutan** – kryssa i det i en 3D-operation när modellen ändå ska skäras ut. Då fräses bara modellen och en remsa runt den, och resten av rutan lämnas orörd. Remsan kan gå några millimeter utanför rutan. Valet gäller både grov- och finfräsningen.
- **Restfräsning** – en finfräsning med en mindre fräs kan kryssa i *Bara det den förra finfräsen inte kom åt (restfräsning)*. Lägg först en vanlig 3D-finfräsning med en större fräs på samma modell. CNC Studio räknar ut ytan den lämnar, och restfräsningen går bara där den inte kom ned: hörn, smala spår, fina detaljer och foten av branta väggar. Djupa rester tas i steg om högst *Djup per steg i djupa rester*, till exempel 1 mm för en konisk 0,8 mm-fräs. Ett vanligt upplägg är grovfräsning och finfräsning med samma 6 mm kulfräs, där finfräsningen har tätare stegning, och sedan restfräsning med en konisk 0,8 mm kulfräs. Det blir två program, ett per fräs.
- **Fickans detaljer** – en mindre fräs tar bara det den större inte nådde: hörn och smala partier. Fickfräsningen ska ligga före i listan och vara minst lika djup. Med flera detaljoperationer tar var och en det som de större fräsarna före den lämnade.
- **V-carvingens bottnar** – en rak fräs rensar de breda plana bottnarna, och V-fräsen tar då bara kanterna. Djupet följer V-carvingen.
- **Fasning** – V-fräsens spets följer formens kant och fasar den. Ange fasens bredd i stället för djup; djupet räknas ut från fräsens vinkel (90° ger lika djupt som brett). Ska delen också skäras ut läggs fasningen som en egen operation. Den körs före utskärningen, medan delen sitter fast.

## Flera operationer på samma form

Listan **Operationer på formen** överst i Fräsning visar den markerade formens operationer i den ordning de körs. Fälten under listan gäller den operation som är markerad, och varje operation har sin egen fräs och alla sina egna inställningar.

- **＋ Lägg till** – välj bearbetning, sedan fräs och värden, och klicka *Spara CAM*. Du kan lägga till hur många du vill.
- **Kopiera** – en till operation med samma inställningar, att ändra fräs eller värden på.
- **▲ ▼** – kör operationen tidigare eller senare. Planfräsning körs alltid först och utvändig kontur sist.
- **Ta bort** (längst ned) tar bara bort den markerade operationen.
- Ändrade värden sparas när du byter till en annan operation på samma form. Byter du till en annan form behöver du klicka *Spara CAM* först.

Maskinen har ingen verktygsväxlare, så varje fräs blir ett eget program. Operationer med samma fräs hamnar i samma program, även från olika former. Behövs en fräs igen efter en annan fräs på samma form blir det ett nytt program, så att ordningen hålls.

Projekt från äldre versioner, där en andra fräs eller en fasning var ett tillägg inuti operationen, delas upp i egna operationer när de öppnas. Körbanorna blir desamma.

## Fräs, djup och hastigheter

- **Fräs** väljs ur verktygsbiblioteket – diameter, matning, nedmatning, djup per pass och varvtal fylls i. Ändra fritt. **Matning, nedmatning och varvtal** ligger direkt under fräsen och gäller bara den operationen.
- **Totalt djup** och **djup per pass**. Vid genomskärning läggs **hållflikar** (antal, bredd, höjd) så att delen sitter kvar.
- **Flytta hållflikarna själv** – dra en gul flik längs banan i ritytan. Högerklicka på en flik för att ta bort den eller fördela flikarna jämnt igen, och på banan för att lägga till en flik där. Flikar som skulle hamna för nära en annan läggs inte ut.
- **Tunt sista lager i stället för flikar** (genomskärning) – sista passet stannar t.ex. 0,3 mm ovanför botten. Delarna sitter kvar i ett tunt lager och skärs med kniv eller slipas loss efteråt – inga flikar att putsa bort.
- **Stegning** för ficka och planfräsning.
- **Dogbones i innerhörn** (invändig och utvändig kontur, ficka) – ett runt urtag i varje skarpt hörn som fräsen inte når, så att en fyrkantig tapp eller del passar i det frästa. Rundade hörn och kurvor lämnas som de är.
- **Avancerat:** rampad nedmatning (vinkel och matning) och fräsriktning (medfräsning eller motfräsning).

Klicka **Spara CAM**. Banan räknas ut direkt och visas som grön streckad linje (fräscentrum) med gula hållflikar.

## CAM-mallar

Överst i Fräsning finns **mallar** – sparade inställningar med ett namn, t.ex. *V-carve 60°, 3 mm* eller *Utskärning 6 mm, 4 flikar*:

- **Använd mall …**: välj en mall, så ersätter den operationen som visas och sparas direkt. Lägg först till en operation om mallen ska bli en till.
- **Spara som mall…**: sparar inställningarna som visas. Är djupet hela materialet blir mallen en genomskärning – den skär genom vilket material den än används på.
- **⋯**: ta bort en mall.

Mallarna följer med via synkmappen, som verktygsbiblioteket. Tre exempel finns från början.

## Jobbet – alla operationer

Panelen **Jobb** (nedanför ritytan) visar alla operationer i körordning, grupperade per fräs, med CAM-kontrollen:

- **Röda** fel stoppar export och körning – till exempel en bana utanför maskinen, för nära en fastspänning eller en V-fräs som valts för ficka.
- **Gula** varningar ska läsas – till exempel tunt golv kvar eller genomskärning utan flikar.
- Klicka på en rad för att gå till formen.

**Beräkna körbanor** räknar om stora former som inte räknas automatiskt.

## Riggblad

**Riggblad…** (i Jobb-panelen och under CAM) öppnar en sida i webbläsaren att skriva ut eller spara som PDF (*Skriv ut → Microsoft Print to PDF*): material och materialtyp, nollpunkt, placering på bordet, en ritning ovanifrån med formerna, körbanorna, fastspänningarna och X0 Y0, programmen i ordning med fräs, varvtal, matning, operationer, djup och tid, rutor att bocka av vid fräsbyten, en checklista före körning och det CAM-kontrollen varnar för.

## Inlay

**CAM → Skapa inlay (hona + hane)…** gör en V-carve inlay: honan V-carvas i det här projektet och hanen blir ett eget, speglat projekt med rätt startdjup och spel för lim.

## Flera fräsar

Maskinen har ingen verktygsväxlare, så varje fräs blir ett eget program, i rätt ordning. Mellan programmen byter du fräs och nollar Z igen – X0 Y0 ändras inte. CNC Studio laddar nästa program när Z är nollad.

När ett program är klart öppnas **Fräsbyte** (finns också under **Maskin → Fräsbyte…**) och leder dig genom bytet:

1. **Till fräsbytet** – maskinen lyfter Z och åker till platsen *Fräsbyte* (lägg till den under Platser…). Utan den lyfts bara Z.
2. **Byt fräs.**
3. **Över probplattan** – maskinen åker tillbaka, högt i luften, dit där Z probades senast. Lägg plattan där och jogga ned till några mm ovanför den. Höjden joggar du alltid själv: en längre fräs skulle annars kunna köra ned i plattan.
4. **Proba Z** – Z0 sätts med den nya fräsen, och nästa program laddas och kontrolleras.
5. **Starta.**

Fönstret låter huvudfönstret vara aktivt, så du kan jogga och trycka STOPP hela tiden. Vill du hellre nolla Z för hand fungerar det som förut – programmet laddas då också.

## 3D-vyn

**F4** visar materialet simulerat i 3D med banorna: blått skär, gult ned/upp i materialet, lila matning i luften (korta lyft mellan banorna), röd snabbförflyttning. Kryssrutan *Förflyttningar i luften* tänder och släcker de röda och lila linjerna. Under körning visas det som är kört i orange och fräsens position live, och **materialet fräses bort efter hand** där programmet har gått – från start visas orört material, inte det färdiga resultatet. Program 2 i ett jobb med flera fräsar börjar med det som program 1 fräste bort. För en G-code-fil från ett annat program antas den valda fräsen (eller Ø 3,175 mm), eftersom filen inte säger vilken fräs den är gjord för. När programmet tas bort visas det planerade resultatet igen. Med stora program, som en finfräsning på hundratusentals rörelser, flyttas den orange gränsen och materialet fram med några sekunders mellanrum i stället för hela tiden. Fräsens markör följer ändå med direkt, och maskinen påverkas inte av hur ofta bilden ritas.

Höger musknapp roterar, hjulet zoomar, mittenknappen panorerar (även Shift + höger knapp; Ctrl + höger knapp zoomar). *Anpassa vy* och *Hela bordet* zoomar om. Kuben nere till höger visar hur vyn är vriden; klicka på en sida eller kant för att titta rakt från det hållet.

Vyn ritas av grafikkortet, så den roterar jämnt även med stora 3D-jobb.

**Linjaler** i 3D: längs materialets främre och vänstra kant (arbetskoordinater, 0 = nollpunkten) och längs bordets kanter (mm från hemhörnet). Kryssrutorna *Linjal: material* och *Linjal: bord* tänder och släcker dem var för sig – samma val som i Visa-menyn, och de gäller även 2D.

# Maskin: ansluta och nolla

## Ansluta

Välj port uppe till vänster och klicka **Anslut**. Statusen (Idle, Run, Hold, Alarm …) visas stort i maskinpanelen. Datorn hålls vaken medan maskinen är ansluten.

Efter start är GRBL oftast låst: kör **Homing ($H)**. Maskinkoordinaterna är kända först efter homing, och de flesta kontroller kräver det.

**Återställ (Ctrl-X)** gör en mjuk återställning – till exempel efter ett larm. Positionen behålls.

## Koordinater

Stora siffror är arbetskoordinater (förhållande till nollpunkten), små är maskinkoordinater (MPos). Koordinatsystemet (G54–G59) väljs överst.

Under siffrorna står **Matning** och **Spindel**: vad maskinen gör just nu, enligt dess statusrapporter. Matningen är farten längs banan i mm/min, även i snabbförflyttningar, och matningsjusteringen står inom parentes i rubriken om den inte är 100 %. Spindeln visar det varvtal GRBL styr ut i varv per minut. Med spindeln för hand står det *för hand* i rubriken, och varvtalet är det programmet anger.

## Nolla

- **X0, Y0, Z0** vid varje axel nollar den axeln där fräsen står – de andra står kvar.
- **Nolla X + Y** nollar båda och behåller Z. Pilen bredvid ger *Vid materialet* – X0 Y0 sätts där materialet ligger enligt placeringen, utan att fräsen rör sig.
- **Gå till X0 Y0** och **Gå till**-knapparna vid varje axel kör dit (Z lyfts först).
- **Gå till en punkt på bordet**: pilen ▾ vid *Gå till X0 Y0*, eller Maskin-menyn. Du anger X och Y i **mm från hemhörnet**, samma mått som linjalerna i maskinvyn och *Material på bordet*. Det är alltid positiva tal, och CNC Studio räknar om till maskinens negativa koordinater (MPos). Knapparna *Materialets nollpunkt* och *Där fräsen står* fyller i måtten, och fönstret visar hela tiden var fräsen står i samma mått. Z lyfts först. Det kräver homing, och punkter utanför det maskinen når stoppas med en förklaring.

När Z nollas står fräsen kvar där den är – nollan flyttas, inte fräsen.

## Jogga

Pilarna joggar X/Y (även diagonalt), Z+/Z− joggar Z. **Klick** = ett steg, **håll inne** = kontinuerlig jogg som stannar när du släpper. Stegen väljs med *Precis / Normal / Snabb* eller fritt.

Tangentbordet fungerar också: piltangenterna för X/Y, Page Up/Down för Z, Esc stoppar. Byt tangenter under *Tangenter…*. En Xbox-kompatibel **gamepad** kan jogga, nolla och pausa (*Gamepad…*, håll LB inne).

## Probning

**Probning…** (Maskin-menyn eller *Probning och mer*):

- **Z** – fräsen söker ned mot plattan, först snabbt sedan långsamt. Z0 sätts på materialytan: kontaktpunkten minus plattans tjocklek.
- **X, Y, XY och XYZ** – i valfritt hörn av materialet. En skiss visar hur fräsen rör sig och var X0 Y0 hamnar.
- **Testa kontakt** innan du probar – rör plattan mot fräsen och se att signalen kommer.
- Plattans tjocklek och alla hastigheter ställs in i fönstret och sparas.

Under probningen blir *Stäng* en STOPP-knapp.

## Planhetskontroll

**Planhet…** probar 5 eller 9 punkter med plattan och visar hur mycket materialet eller offerskivan lutar eller bågnar, med förslag på vad du kan göra.

## Platser

**Platser…** sparar maskinpositioner som *Fräsbyte* och *Parkering*. En knapp per plats i maskinpanelen – ett klick och maskinen åker dit (Z först). Platserna hör till maskinen, inte projektet. X och Y skrivs och visas i mm från hemhörnet, och Z i mm ned från toppen. De sparas i maskinkoordinater, så sparade platser behåller sin position.

# Köra program

## Ladda

Under **Program**:

- **Ladda från projektet** – skapar och kontrollerar G-code från projektet (samma kontroller som export). Med flera fräsar laddas program 1, och nästa laddas när du nollat Z med nästa fräs.
- **Öppna G-code-fil…** – kör ett program från ett annat CAM-program. Filen kontrolleras för GRBL (kommandon GRBL inte har stoppas) och du ser utbredning, djup, matning och tid innan den laddas.
- **G-code-editor…** – se *G-code-editorn*.
- **Senast körda** – dubbelklicka för att öppna och ladda samma program igen.

## Kontrollera innan körning

- **Kontrollkör ($C)** – GRBL läser hela programmet utan att röra sig och rapporterar fel.
- **Rita konturen…** – fräsen åker runt programmets yttre gräns högt i luften, så att du ser att det ryms på materialet och går fritt från fastspänningarna.
- Starta kontrollerar själv att hela banan ryms i maskinen med den nollpunkt som är satt, och att X/Y-nollan stämmer med materialets placering.

## Starta, paus och stopp

Under **Körning**:

- **▶ Starta** – kräver homing. Programmet skickas en rad i taget.
- **❚❚ Paus** – mjuk inbromsning (feed hold). Fortsätt med samma knapp.
- **■ Stopp** – bromsar, väntar tills maskinen står still och återställer. Positionen behålls.
- **STOPP** i maskinpanelen fungerar alltid.

Under körningen visar Körning raden, andelen klart och **ungefär hur lång tid som är kvar**, med klockslaget då programmet blir klart. I början bygger tiden på programmets uppskattning, rättad med vad tidigare körningar på maskinen har tagit. Ju mer av programmet som har gått, desto mer räknas den med körningens egen takt. Då kommer matningsjusteringen, accelerationer och långsamma hörn med. Pauser räknas inte.

Medan programmet kör kan du ändra **matning** och **spindel** (−10/−1/100/+1/+10 %) och **snabbgång** (25/50/100 %), och slå på/av spindel och kylning.

Sitter X0 Y0 mer än 1 mm från materialets nollpunkt i projektet säger Maskinstyrning det, och **Flytta materialet till nollpunkten** flyttar materialet i projektet dit (maskinen rör sig inte). Maskinen fräser alltid där X0 Y0 är satt; placeringen behövs för att vyerna och kontrollen av fastspänningarna ska stämma. **Stopp** bromsar in, väntar tills maskinen står still och återställer sedan GRBL. Positionen behålls, så du kan starta igen utan homing. Det står vid vilken rad programmet stoppades. *Starta* kör från början, och *Starta från rad…* fortsätter där du vill. Styrs fräsen för hand pausar programmet med M0 där spindeln ska startas eller ställas om. Då visas en ruta *Programmet väntar* med varvtalet, och statusraden säger PAUSAD – starta fräsen och klicka **Fortsätt programmet** (eller Fortsätt i Körning). Rutan stängs själv när programmet kör vidare.

## Avisering

När programmet är **klart**, **väntar** vid en paus i programmet (M0, t.ex. för att starta fräsen), **stoppas** av ett fel eller maskinen får **larm**:

- datorn spelar ett ljud (olika för klart, väntar och larm) och knappen i aktivitetsfältet blinkar om CNC Studio inte är i förgrunden,
- mobilsidan (Styr från mobilen) visar en färgad banderoll, vibrerar och piper. Tryck en gång någonstans på sidan efter att den öppnats, annars får den inte pipa.

Ljudet på datorn stängs av under **Maskin → Ljud vid klart, paus och larm**. Din egen Paus eller Stopp aviseras inte.

## Simulera utan maskin

**Simulera…** under Program spelar upp det laddade programmet, från projektet eller en G-code-fil, utan att något skickas till maskinen. Maskinvyn och 3D-vyn visar det som under en riktig körning: den körda delen i orange, materialet som fräses bort i 3D och en markör för fräsen.

- **Spela och pausa** med knappen eller mellanslag. Välj hastighet, 1×–1000×, och dra i tidsreglaget för att hoppa fram eller tillbaka. **◀ Rad** och **Rad ▶** stegar en programrad i taget. Fönstret visar tid, rad med G-code, läge och matning.
- **Tiden** räknas med programmets matning (F) och maskinens snabbhastigheter ($110–$112) för G0, utan acceleration. En verklig körning tar oftast något längre.
- **En fil som GRBL inte kan köra,** till exempel med verktygsbyte (M6) eller borrcykler, kan ändå öppnas med *Simulera utan maskin*. Den laddas då bara för simulering och kan inte startas.
- **Inget material i projektet?** Då föreslås material ur filen: från en kommentar `(STOCK/BLOCK,…)` eller programmets utbredning, med Z0 på ovansidan. Fräsen tas från en kommentar `(TOOL/MILL,…)` om filen har en. Ändringen kan ångras med Ctrl+Z.
- **Simuleringen stängs** när ett annat program laddas eller en riktig körning startar.

## Starta från rad

**Starta från rad…** börjar programmet längre fram, till exempel efter en del som redan är gjord. Välj rad, skriv radnumret eller hoppa till en del. Mitt i en fräsning börjar det på närmaste säkra punkt före raden, och fönstret visar hur maskinen kör in: Z upp, XY dit, spindeln på, ned och vidare.

## Efter ett avbrott

Jobbets läge sparas efter varje rad. Avbryts det – strömavbrott, larm, datorn som startar om – visas **AVBRUTET JOBB** under Program. **Återuppta…** homar och fortsätter från en punkt som säkert redan är fräst. Programmet varnar om nollpunkten har ändrats sedan jobbet startade.

## G-code-editorn

**Arkiv → G-code-editor…** eller knappen under Program öppnar ett fönster för G-code – en fil från ett annat program eller ett av CNC Studios egna:

- **Redigera som text.** Programmet kontrolleras medan du skriver.
- **Spegla** vänster–höger eller fram–bak, **rotera** 90° eller 180° – kring banans mitt eller kring X0 Y0.
- **Flytta** ett antal mm, eller **till nollpunkten** (banans främre vänstra hörn på X0 Y0).
- **Kopior i rutnät** – kolumner, rader och avstånd. Mellan kopiorna lyfts fräsen till programmets högsta Z.
- **Ångra ändring**, **Spara**, och **Ladda för körning** (även osparat).

Bara X och Y ändras – Z, matning och varvtal står kvar, och bågar följer med. Program i tum och rader med G10/G28/G30/G92 ändras inte.

# Mer i Maskin

## Makron

Egna kodbitar som körs med ett klick (fliken **Makron**). *Ny…* öppnar en editor där färdiga rader kan infogas och förklaras. Makron som kan röra maskinen visar raderna och frågar först. Inställningar ($n=) och liknande stoppas – de görs i Maskininställningar.

**Egen G-code vid start och stopp.** I makroeditorn kan ett makro under *Körs automatiskt* sättas att köras vid ett av tre tillfällen. Varje tillfälle kan ha ett makro. Väljer du ett tillfälle som ett annat makro redan har, tas det från det makrot.

- **Före varje program:** körs när du startar, också från rad och vid återupptagning. Det kan till exempel slå på dammsugaren eller köra fram till en startpunkt. Stoppas makrot eller går det fel, startar inte programmet.
- **När ett program har körts klart:** körs till exempel för att lyfta Z och parkera, eller stänga av något.
- **Efter Stoppa:** körs när maskinen har stannat efter att du klickat Stoppa. Efter ett fel eller larm körs det inte, eftersom maskinen då är låst.

Makrona körs utan att fråga, eftersom du själv har bestämt när de ska köras. Stoppa stoppar också dem. Det finns inget makro vid paus. När maskinen står i paus tar GRBL inte emot G-code. Den startar först när du klickar Fortsätt.

## Planfräsa offerskivan

**Maskin → Planfräsa offerskivan…** fräser offerskivan plan med en bred fräs, över hela bordet eller en del av det. Det blir ett eget projekt.

## Styr från mobilen

**Maskin → Styr från mobilen…** → *Starta* visar en adress och en PIN-kod. Öppna adressen i telefonens webbläsare (samma wifi). På telefonen finns STOPP, jogg, nollning, homing, paus/fortsätt, platser och överstyrningar. Program startas och spindeln slås på bara vid datorn.

## Maskinens verktyg

- **GRBL-konsol** – skicka kommandon direkt och se svaren.
- **Maskininformation** – firmware, aktiva lägen och ingångarna live.
- **Testa gränslägesbrytare** – tryck på brytarna och se att de registreras.
- **Maskinlogg och underhåll** – körda jobb, larm, total körtid och underhåll i körtimmar (blir gult och rött när det är dags).
- **Kalibrering** (under Maskiner) – steg/mm och vinkelkontroll (squaring).

**Tidsuppskattningen lär sig.** Den uppskattade körtiden räknas från banornas längd och matningen, men utan acceleration. Därför tar maskinen oftast lite längre tid. Varje körning sparas i maskinloggen med sin uppskattning och den tid maskinen stod i paus. Det gäller både pauser du gör och M0, till exempel när fräsen ska startas för hand. Efter två hela körningar visas också *Efter n körningar på maskinen: …*, till exempel *+18 %*. Det är medianen av de senaste tio körningarna, räknat utan pauserna.

Stoppade och återupptagna körningar räknas inte. Det gör inte heller program kortare än en minut eller körningar som avviker kraftigt.

# Bibliotek

## Verktygsbiblioteket

**CAM → Verktygsbibliotek…** – fräsar i kategorier med diameter, typ (rak, kulfräs, V-fräs, konisk kulfräs), skaftmått, inköpsställe och skärdata per material. Fräsen du väljer i Fräsning fyller i matning, varvtal och djup.

**Konisk kulfräs:** ange kulans diameter (2 × spetsradien, R0,8 ger 1,6 mm) och hela spetsvinkeln. En fräs som säljs som 5,5° per sida har 11° spetsvinkel. Den används bara för 3D-fräsning.

**Körtid och slitage.** Varje gång ett program från CNC Studio körs läggs tiden till på fräsen i programmet. Det gäller även en körning som stoppas. G-code från andra håll räknas inte, eftersom den inte säger vilken fräs den använder. Under **SLITAGE** syns tiden sedan bytet och den totala körtiden.

- **Påminn efter (timmar):** när fräsen har kört så länge sedan bytet säger CNC Studio till i klart-rutan att det är dags att byta eller slipa den. Tomt betyder ingen påminnelse.
- **Ny/slipad – nollställ:** tiden sedan bytet börjar om. Den totala körtiden finns kvar. Klicka *Spara fräsen* efteråt.

## Materialbiblioteket

**CAM → Materialbibliotek…** – material i kategorier. Materialtypen i projektet bestämmer vilken skärdata som hämtas.

# Felsökning

## Programmet stoppar export eller körning

Dialogen listar vad som måste åtgärdas, med ett förslag och en knapp som tar dig dit. Knappen byter till rätt arbetsyta, öppnar panelen och sektionen och markerar fältet. Z-höjderna och MPos Z hamnar i panelen *Maskinbord* i Maskin, och materialet och dess placering i *Egenskaper* i Design. Vanligast:

- **Inget material** – lägg till material under Projekt och material.
- **Körbanan är inaktuell** – klicka *Beräkna körbanor*.
- **Maskinens Z vid materialytan okänd** – homa, nolla Z (eller proba) och klicka *Läs från maskinen ($#)*.
- **Banan utanför maskinen** – flytta materialet på bordet eller formen på materialet.

## Larm

Ett larm (ALARM) stoppar maskinen. Läs meddelandet i maskinpanelen, åtgärda orsaken och klicka **Återställ (Ctrl-X)**, homa sedan igen. Vanliga larm: gränslägesbrytare påverkad (1), mjuk gräns (2), probning utan kontakt (5).

## Loggar

**Hjälp → Loggar och fellogg…** visar felloggen, loggar från maskinstyrningen och första test samt säkerhetskopior av $$. Skicka gärna en logg när något har gått fel.

## Tangentbordsgenvägar

- **F1** Design, **F2** CAM, **F3** Maskin, **F4** 2D/3D, **Shift+F1** den här manualen
- **Ctrl+N / O / S** Nytt, Öppna, Spara – **Ctrl+Shift+S** Spara som
- **Ctrl+Z / Y** Ångra, Gör om – **Ctrl+A** Markera alla – **Ctrl+D** Duplicera – **Delete** Ta bort
- **Ctrl+G / Ctrl+Shift+G** Gruppera, Avgruppera – **Ctrl+R / Ctrl+Shift+R** Rotera 90° medurs, moturs
- **Ctrl+I** Importera SVG/DXF – **Ctrl+E** Exportera G-code
- **F** Anpassa vyn till materialet
- Jogg: piltangenterna, Page Up/Down, Esc stoppar (när det är påslaget under Tangenter…)
