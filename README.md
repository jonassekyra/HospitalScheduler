# Hospital Shift Scheduler

Vícevláknová aplikace v C# (.NET 10) pro generování a ověřování rozpisů směn lékařů v nemocnici na základě kombinatorických, kvalifikačních, kapacitních a párových omezení. Součástí je webové rozhraní pro živý monitoring vláken, úpravu pravidel za běhu, analýzu úzkých hrdel (heatmapa) a export rozpisů.

**Autor:** Jonáš Sekyra  
**Škola:** SPŠE Ječná, Praha 2  
**Technologie:** C# / .NET 10, ASP.NET Core, xUnit, HTML5 / CSS3 / JavaScript  

---

## Rychlé spuštění (bez Visual Studia i bez .NET SDK)

1. V kořenové složce projektu spusťte soubor **`run.bat`**.
2. Spustí se lokální webový server (samostatný `Release` build ve složce `bin/`) a automaticky se otevře prohlížeč s aplikací.
3. Pro korektní ukončení aplikace i konzolového okna použijte tlačítko **Quit** v pravém horním rohu rozhraní.

## Spuštění ze zdrojových kódů a testy

Vyžaduje nainstalované **.NET 10 SDK**.

```powershell
# Spuštění webové aplikace ze zdrojových kódů
dotnet run --project src/HospitalScheduler

# Spuštění všech automatických xUnit testů (9 testů)
dotnet test test/HospitalScheduler.Tests

# Sestavení samostatného Release balíku do složky /bin/
dotnet publish src/HospitalScheduler/HospitalScheduler.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o bin

## Dokumentace

Kompletní technická a uživatelská dokumentace (architektura, vícevláknová synchronizace, konfigurace, chybové stavy, výsledky testů a benchmarky) je k dispozici v souboru [doc/DOKUMENTACE.pdf](doc/DOKUMENTACE.pdf).