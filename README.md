AppliLeCrocodile est une application cross plateforme (Windows, Mac, Linux, Android et iOS) affichant la carte du bar Le Crocodile, situé dans le 5ᵉ arrondissement de Paris.

Vous y trouverez plus de 100 cocktails disponibles à la carte, ainsi que des fonctions de filtrage.

Développée en C# avec Avalonia pour Android, iOS et Desktop.

## Cocktail catalogue

The menu has five sections: cover, presentation, cocktails, soft drinks, and beers/shooters/snacks.
Swipe horizontally between sections and scroll vertically through the two-column cocktail catalogue.
Cocktails are alphabetical in row order, from left to right and then top to bottom.

Search matches cocktail names and ingredients, ignoring accents and case. Advanced filters combine with search:
selected alcohol levels are alternatives, while a cocktail must contain every selected ingredient.
Favorites and a minimum average rating can further restrict results. Rating sorting retains alphabetical order for ties.
Reset clears search and all filters without removing saved favorites.

`AppliLeCrocodile/Assets/Save/cocktails.json` keeps the menu available offline, including ingredients and optional descriptions.
Alcohol levels come from server votes.

### Cocktail photos

Deploy the updated API before distributing the app. The backend owns `LeCrocodile.Reviews.Api/Assets/assets.json`
and `Assets/Images/Cocktails/`. Photo changes require no mobile build. The mobile app excludes the old photo folder.

Opening a detail first checks the disk cache for its cocktail. A successful download is stored in its original
compressed format after decoding. For seven days from download, opening the same photo also works offline.
Reading it never extends its lifetime. On the next access, an expired or damaged file is discarded and fetched again.
The phone can reclaim cache space earlier. A storage failure still allows the current photo to be displayed.

On a cache miss the app requests `GET /api/v1/cocktails/{id}/photo?userId={uuid}` with the same installation ID as reviews.
HTTP 200 returns JPEG XL or JPEG. The client limits the encoded response to 16 MiB and decodes at a target width
of 900 pixels. An unreadable JXL triggers one JPEG-only request. HTTP 204 keeps the “Photo à venir” placeholder.
Network, server and image errors display a separate retry button. Closing the detail cancels the request.
Missing photos and errors are never cached. Reviews refresh independently of the photo cache.

### Favorites and reviews

Favorites are stored in `LeCrocodile/favorites.json` under the platform's local application data directory.
Writes are asynchronous and replace the file atomically. Invalid existing files are reported instead of overwritten.

`CompositionRoot` registers `HttpCocktailReviewService`. Reviews are retrieved from the HTTPS API when a cocktail detail
opens, when the user refreshes it, and after a successful submission. Comments load in pages of 20; the displayed average
and the rating filters always use the aggregate of all reviews. The catalogue fetches lightweight summaries at startup.
`DemoCocktailReviewService` remains available for tests and explicit demonstrations only.

Release builds use `baseUrl` in `AppliLeCrocodile/Assets/Configuration/reviews-api.json`.
Photos and reviews share that HTTPS endpoint. Use a reachable DNS name and a certificate trusted by Android/iOS.
Certificate validation is enabled and redirects are refused.

The backend and its Windows setup guide are in the sibling `../AppliLeCrocodileServer` directory.
Keep both directories beside one another: the application references its `LeCrocodile.Reviews.Contracts` project,
which targets .NET 10 together with the API and mobile projects.

The detail view opens a comment form with a nickname, a 1–5 star selector, and a comment.
`IReviewerNameStore` persists only the nickname in `LeCrocodile/reviewer-name.json` under local application data.
It is requested on the first submission and reused across cocktails and application restarts, without authentication or accounts.
Review text and ratings are not stored locally; failed submissions keep the draft open for retry.
`IInstallationIdentity` atomically creates a random 128-bit UUID in `LeCrocodile/installation-id.txt` on the initial
review-service initialization and reuses it on every request. It is an anonymous installation identifier, not authentication.
Sending another review for the same cocktail updates that installation's previous rating and comment.
The server returns HTTP 429 with `Retry-After` when an IP exceeds five accepted requests in a rolling second.
The client spaces its own requests and performs one bounded retry for HTTP 429/503. Offline failures preserve the menu.

## Local Desktop testing

Debug builds use `http://127.0.0.1:7443/` for all API calls, with no fallback to production.
Loopback refers to the machine running the client. For a test on the Docker Desktop host, run these commands
from the application repository in PowerShell.

```powershell
docker compose -f ..\AppliLeCrocodileServer\compose.yaml up -d --build reviews
Invoke-RestMethod http://127.0.0.1:7443/health
dotnet run --project AppliLeCrocodile.Desktop -c Debug
```

Compose publishes port 7443 on all host IPv4 interfaces. The Debug client connects through loopback.
After editing the backend photos or manifest, rebuild the container with the first command.
Debug uses a separate seven-day photo cache. To see replacements immediately on Windows, close the app and
clear only `%LOCALAPPDATA%\LeCrocodile\CocktailPhotos\Debug`.

## Android release

Follow the [signed Android App Bundle instructions](Deployment/Android.md) to build the Google Play package.

## Regression checks

The regression executable checks real menu data, ordering, combined filters, navigation, photo decoding with
headless Avalonia and Skia, offline photo access, expiration, concurrent requests, reviews, favorite persistence,
concurrent saves, and storage failures.

```powershell
dotnet run --project AppliLeCrocodile.Tests -c Release
```

<img width="2160" height="3027" alt="croco" src="https://github.com/user-attachments/assets/66dafd42-e3fd-469c-b614-47101ce7a918" />
