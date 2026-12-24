# Kino Sofa

Filmų grotuvas „Windows“ kompiuteriui, lietuvių ir anglų kalbomis. Jis rodo filmus iš jūsų pačių aplanko (MKV, MP4, AVI) dideliu tekstu, kad būtų patogu žiūrėti per televizorių.

*A movie player for Windows in Lithuanian and English, for your own local movies. [English below](#in-english).*

## Įdiegimas

1. Atsisiųskite `KinoSofaSetup.msi` iš [naujausios versijos](https://github.com/xtazon/kino-sofa/releases/latest).
2. Atidarykite failą. Programa įdiegiama tik jūsų „Windows“ paskyrai, administratoriaus teisių nereikia.
3. „Windows“ gali parodyti mėlyną langą „Windows apsaugojo jūsų kompiuterį“, nes programa neturi mokamo skaitmeninio parašo. Tada spauskite „Daugiau informacijos“ ir „Vis tiek vykdyti“.
4. Pirmą kartą atidarę pasirinkite aplanką su filmais.

Reikia 64 bitų „Windows 10“ (2004 ar naujesnės versijos) arba „Windows 11“. Naujos versijos pačios neįsidiegia: atsisiųskite naują failą ir atidarykite jį.

## Ką jis moka

- **Dvi kalbos.** Mygtukas viršutiniame dešiniajame kampe perjungia lietuvių ir anglų kalbas.
- **Lietuviškas garsas pirmas.** Jei filmas turi lietuvišką garsą, jis įjungiamas pats. Jei neturi, parenkamas angliškas, paskui rusiškas. Anglų kalbos režime pirmas yra angliškas.
- **Paieška balsu.** Sakykite „kas nors juokingo apie banditus“ arba „liūdna istorija iki ašarų“. Kalba atpažįstama jūsų kompiuteryje, garsas niekur nesiunčiamas.
- **Anonsai.** Programa atsidaro su atsitiktinio filmo anonsu, paskui rodo filmą, tada kitą anonsą ir kitą filmą.
- **Informacija apie filmus.** Pats randa plakatą, šalį, biudžetą, IMDb įvertinimą ir anonsą. Į internetą siunčiamas tik filmo pavadinimas, metai ar numeris, niekada ne pats filmas.
- **Serialai** tęsiami nuo tos vietos, kur baigėte.

Jei filmo aprašymo lietuvių kalba nėra, programa parodo jo žanrą ir aktorius, o jei nėra lietuviško pavadinimo, rodomas originalus.

## In English

Download `KinoSofaSetup.msi` from the [latest release](https://github.com/xtazon/kino-sofa/releases/latest) and open it. It installs for your Windows account only, without administrator rights. Windows may warn that the publisher is unknown, because the installer has no paid signature: choose "More info", then "Run anyway". The button in the top right corner switches to English.

The player picks the sound by itself: Lithuanian first, then English, then Russian. In English mode English comes first. Speech is recognised on your computer and is never sent anywhere. To find details, only the title, year or number of a movie is sent to Wikidata, Wikipedia, IMDb, KinoCheck and YouTube.

### Build

1. Install .NET SDK 10.
2. For the voice, put the speech models into these folders. Without them the app is built without the voice, and the microphone button is hidden.
   - `speech-lt`: `model.int8.onnx` and `tokens.txt` from the `model` folder of [liepa3.zipformer-ctc.v01](https://huggingface.co/vdu-liepa3/liepa3.zipformer-ctc.v01)
   - `speech-en`: `model.int8.onnx` and `tokens.txt` from [sherpa-onnx-nemo-ctc-en-conformer-large](https://huggingface.co/csukuangfj/sherpa-onnx-nemo-ctc-en-conformer-large)
3. `dotnet publish KinoSofa.csproj -c Release -r win-x64 --self-contained true -o installer\publish`
4. `dotnet build installer\installer.wixproj -c Release`

Raise the version in `KinoSofa.csproj` and `installer\Package.wxs` for every new installer.

`vlc` holds the needed parts of the official VLC 3.0.24, unchanged. The NuGet package of VLC lacks the AC3 part that AVI movies need.

### Where things are

- `lt` and `en`: everything that depends on the language: texts, voice tips, words for the search, and descriptions written by hand, by IMDb number.
- `VoicePhrases.cs`: what can be said, in both languages. `VoiceCommands.cs`: how it is understood.
- `Lithuanian.cs` and `English.cs`: word endings and numbers. `MovieSearch.cs`: the search by meaning.
- `Texts.cs`: the language of the app and the order of the sound languages.
- `tmdb-key.txt` in `%LOCALAPPDATA%\KinoSofa`: an optional free key from themoviedb.org, for more trailers.

## Licencija / Licence

[GPL-3.0](LICENSE). Kitų autorių dalys / Parts by others: [THIRD-PARTY.md](THIRD-PARTY.md).
