# Signed Android App Bundle

Deploy the backend with the photo endpoint before releasing this version.
Run in PowerShell from the solution directory. The command reads the existing keystore and the password in
`AppSigning/secret.json` locally. Keep `AppSigning` private.

```powershell
dotnet run --file .\Deployment\PublishAndroid.cs -- 5 1.0.4
```

Upload `bin\GooglePlay\LeCrocodile-1.0.4-5-Signed.aab` to Google Play Console.

For the next release, choose a version code higher than the highest one already used in Play Console.
For example, after code 5 run

```powershell
dotnet run --file .\Deployment\PublishAndroid.cs -- 6 1.0.5
```
