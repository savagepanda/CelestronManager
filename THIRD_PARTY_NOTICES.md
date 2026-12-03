# Third-party notices

OpenGoTo's own code is under the MIT License (see [LICENSE](LICENSE)). It includes or uses the following works, which keep their own licenses.

## Data included in the app

### OpenNGC: `src/OpenGoTo.Core/Data/catalog.csv` (deep-sky objects)

The deep-sky rows of `catalog.csv` are derived from [OpenNGC](https://github.com/mattiaverga/OpenNGC) by Mattia Verga, licensed under [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). They were changed from the original: fields were selected, converted and merged with the star list by `tools/build_catalog.py`. **This derived data is under CC BY-SA 4.0, not MIT.** If you redistribute it, changed or not, keep this attribution and share it under the same license.

### Yale Bright Star Catalogue: `catalog.csv` (stars)

Star rows come from the Yale Bright Star Catalogue, 5th revised edition (Hoffleit & Warren 1991), via [VizieR](https://vizier.cds.unistra.fr/) catalogue V/50. It is freely distributed by the CDS and NASA's Astronomical Data Center.

### World Atlas of Artificial Night Sky Brightness: `src/OpenGoTo.Core/Data/skyglow.bin`

How much artificial light brightens the sky at each place comes from the World Atlas of Artificial Night Sky Brightness, licensed under [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/). It was changed from the original: `tools/build_skyglow.py` averaged the 30-arcsecond map into 2-arcminute cells, kept the original 30-arcsecond cells only in and around towns and cities (where the sky changes faster than 2-arcminute cells show), and stored each cell to about 0.05 magnitudes. **This derived data is under CC BY-NC 4.0, not MIT: it may not be used for commercial purposes.** To use OpenGoTo commercially, remove the file (the app then assumes a suburban sky unless one is set by hand) or get permission from the atlas's authors. Its citations, which the licence asks be kept:

1. Falchi, F.; Cinzano, P.; Duriscoe, D.; Kyba, C. C. M.; Elvidge, C. D.; Baugh, K.; Portnov, B.; Rybnikova, N. A.; Furgoni, R. (2016): Supplement to: The New World Atlas of Artificial Night Sky Brightness. GFZ Data Services. https://doi.org/10.5880/GFZ.1.4.2016.001
2. Falchi F, Cinzano P, Duriscoe D, Kyba CC, Elvidge CD, Baugh K, Portnov BA, Rybnikova NA, Furgoni R. The new world atlas of artificial night sky brightness. Science Advances. 2016;2(6):e1600377. https://doi.org/10.1126/sciadv.1600377

### Yale Bright Star Catalogue: `src/OpenGoTo.Core/Data/starfield.txt`

The stars of the sky darkness test's charts (all of the catalogue down to magnitude 6.5), made by `tools/build_starfield.py`, from the same catalogue and source as the star rows above.

### d3-celestial: `src/OpenGoTo.Core/Data/constellations.txt`

Constellation figures and names are converted from [d3-celestial](https://github.com/ofrohn/d3-celestial) by `tools/build_constellations.py`.

```
Copyright (c) 2015, Olaf Frohn
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

* Neither the name of the copyright holder nor the names of its
  contributors may be used to endorse or promote products derived from
  this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Data downloaded while the app runs

These are fetched from their services when the feature is on; none is bundled.

| Data | Source | Terms |
|---|---|---|
| Map tiles | [OpenStreetMap](https://www.openstreetmap.org/copyright) | © OpenStreetMap contributors, ODbL. Tile use follows the [OSM tile usage policy](https://operations.osmfoundation.org/policies/tiles/). |
| Weather forecast | [Open-Meteo](https://open-meteo.com) | CC BY 4.0, free for non-commercial use |
| Satellite orbits | [CelesTrak](https://celestrak.org) | Public orbital data |
| Satellite brightness and sizes | [Mike McCants' qs.mag](https://www.mmccants.org/) | Public amateur data |
| Aircraft positions | [adsb.lol](https://adsb.lol) | ODbL |
| Aircraft models and routes | [adsbdb.com](https://www.adsbdb.com) | Free public API |
| Info cards: article text and pictures | [Wikipedia](https://en.wikipedia.org) and [Wikimedia Commons](https://commons.wikimedia.org) | Text CC BY-SA 4.0; pictures under their own licences (each links to its file page). Shown, not stored. |
| Info cards: stars and deep-sky objects | [SIMBAD](https://simbad.cds.unistra.fr), via the CDS Sesame resolver | "This research has made use of the SIMBAD database, CDS, Strasbourg Astronomical Observatory, France." |
| Info cards: satellites | [Wikidata](https://www.wikidata.org) and [SatNOGS DB](https://db.satnogs.org) | Wikidata CC0; SatNOGS DB CC BY-SA 4.0 |
| Info cards: aircraft photos | [Planespotters.net](https://www.planespotters.net) public photo API | © each photographer; shown with their name and a link to the photo, as the API's terms ask |

## Libraries (NuGet)

All MIT-licensed: [ASCOM.Alpaca.Components and ASCOM.Com.Components](https://github.com/ASCOMInitiative/ASCOMLibrary), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet), [QRCoder](https://github.com/codebude/QRCoder), System.IO.Ports and Microsoft.Extensions.Hosting (the [.NET runtime](https://github.com/dotnet/runtime)). Tests use xUnit (Apache 2.0) and coverlet (MIT).

## Methods and references

Sun, Moon and planet positions follow Paul Schlyter's *How to compute planetary positions*. Moonlight in the sky follows Krisciunas & Schaefer, *A model of the brightness of moonlight* (PASP 103, 1991); the faintest star the eye sees under a sky of a given brightness, the usual fit to Schaefer's model of the eye; the star-count test, the method of the [Globe at Night](https://globeatnight.org) project. SGP4 follows Vallado, Crawford, Hujsak & Kelso, *Revisiting Spacetrack Report #3* (2006). The AUX command codes, position format and rate units are taken from the INDI `celestronaux` driver's documentation of the protocol. Astronomy routines are checked against Jean Meeus, *Astronomical Algorithms*.

## Trademarks

Celestron, NexStar, SkyPortal and StarSense are trademarks of Celestron, LLC. Meade, Sky-Watcher, iOptron and other names belong to their owners. This project is not affiliated with, endorsed by or supported by any of them.
