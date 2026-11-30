# Code signing, SmartScreen and winget publishing for an open-source Windows app (late 2026)

Scope: one open-source developer, possibly in India, shipping a WinUI 3 app (unpackaged, self-contained) through GitHub Releases.
All pages were retrieved on **2026-12-01** unless another date is given. Prices are as shown on that date.

---

## 1. SmartScreen in 2026: unsigned vs OV vs EV, MotW on zips, Smart App Control

### Takeaway
SmartScreen now treats every signed file the same way, OV or EV: a new file is "unrecognized" until its hash or the signing certificate earns reputation through download volume. Microsoft's own docs say EV no longer bypasses SmartScreen.
- Signing still pays off in three ways:
  - it shows a verified publisher name;
  - reputation carries over from one release to the next under the same certificate (unsigned files start at zero on every release);
  - Smart App Control on Windows 11 blocks unsigned files outright unless they already have a positive reputation.
- Only Microsoft Store distribution avoids the warning completely.

### Cited Findings
- **The two signals.** SmartScreen checks (1) publisher reputation (is the file signed, and is the certificate a known, trusted publisher?) and (2) file-hash reputation. Even a signed new binary "could still show a SmartScreen warning until its hash or publisher certificate accumulates sufficient evidence of positive reputation." — [Microsoft Learn: SmartScreen reputation for Windows app developers (ms.date 2026-05-04, updated 2026-08-17)](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **Unsigned files.** Reputation must build "for each new version of your files, starting with zero reputation. Reputation cannot transfer from previous versions unless both were signed using the same publisher identity." — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **First-download behaviour by certificate type** — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation):

  | Signed with | First download |
  |---|---|
  | Microsoft Store | No warning |
  | OV or EV certificate | Warning ("unrecognized") until reputation accumulates; the verified publisher name is shown |
  | Nothing | "Windows protected your PC"; the user must pick "Run anyway"; enterprise policy can block continuing |
  | Self-signed certificate | Same as unsigned |
- **EV.** Microsoft states: "EV certificates no longer bypass SmartScreen. Years ago, signing files with an Extended Validation (EV) code signing certificate would result in positive SmartScreen reputation by default, but this behavior no longer exists... Paying a premium for EV solely to avoid SmartScreen warnings is no longer justified." — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **When the change happened.** Secondary sources put it in 2024:
  - a ToDesktop PSA says EV instant reputation was removed in 2024 — [ToDesktop blog](https://www.todesktop.com/blog/posts/windows-apps-psa-ev-certs-do-not-grant-immediate-reputation-anymore);
  - a Microsoft Q&A answer says "since 2024, EV and OV certificates are treated the same for SmartScreen; reputation accumulates per file hash over time" — [Microsoft Q&A](https://learn.microsoft.com/en-us/answers/questions/5900208/smartscreen-reputation-reset-following-ev-certific);
  - DigiCert says Microsoft "no longer guarantees that EV-signed applications will avoid SmartScreen warnings automatically" — [DigiCert KB](https://knowledge.digicert.com/alerts/ev-signed-application-showing-microsoft-defender-smartscreen-warnings).

  I found no official Microsoft announcement with an exact date.
- **How long reputation takes.** "There is no exact threshold, but it can take several weeks and hundreds of clean installs from a wide audience." There is "no need (or mechanism) to manually submit a file for SmartScreen reputation review for consumer endpoints." The WDSI file submission portal exists for enterprise admins. — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **Microsoft's best practices:**
  - sign every release;
  - keep one signing identity, because changing certificates affects publisher trust;
  - don't modify files after signing;
  - never sign PUA-like software, or the certificate can earn *negative* reputation.

  — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **Smart App Control (SAC).** "On Windows 11 devices, the Smart App Control feature may supersede SmartScreen Application Reputation. Smart App Control will block execution of unsigned files unless the file has a positive reputation. Smart App Control signature checks apply to all executable files, not just those downloaded from the Internet." — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **No per-app SAC bypass.** Microsoft's SAC FAQ says unsigned apps and apps with an invalid signature are blocked and there is no way to allow an individual app. Its suggested fixes are to turn SAC off or ask the developer to sign the app. — [Microsoft Support: Smart App Control FAQ](https://support.microsoft.com/windows/smart-app-control-faq-285ea03d-fa88-4d56-882e-6698afdb7003)
- **Re-enabling SAC.** The same FAQ says recent Windows updates let users turn SAC back on without a clean reinstall; earlier that wasn't possible. — [Microsoft Support: SAC FAQ](https://support.microsoft.com/windows/smart-app-control-faq-285ea03d-fa88-4d56-882e-6698afdb7003)

  PCWorld (2026-10-19) reports that after the October 2026 update (KB5127648) the SAC toggle is greyed out for some users. This is unverified against Microsoft's release notes. — [PCWorld](https://www.pcworld.com/article/3263770/windows-11s-october-update-blocks-smart-app-control-heres-the-fix.html)
- **Mark of the Web (MotW) and zips.**
  - Windows Explorer's built-in ZIP handler and WinRAR propagate MotW to extracted files — [7-Zip patch discussion on SourceForge](https://sourceforge.net/p/sevenzip/patches/387).
  - 7-Zip has supported propagation since 22.0 but it is **opt-in**: the `WriteZoneIdExtract` value is absent by default. Testers found files extracted with 7-Zip 24.09 had no `Zone.Identifier`, so SmartScreen was not invoked. The GUI setting is under Tools > Options > "Propagate Zone.Id stream", and the CLI switch is `-snz`. — [SANS ISC diary "7-Zip & MoW"](https://isc.sans.edu/diary/7-Zip+%26+MoW/28810); [Cyber Security News](https://cybersecuritynews.com/7-zip-mark-of-the-web-bypass/amp/) (secondary)

### Inferences
- **Unsigned exe in a zip from GitHub Releases.** If the user extracts with Explorer (the default for most people), the exe inherits MotW and shows the full "Windows protected your PC" prompt on launch, and again for every new release, because unsigned reputation is per hash. If they extract with default-settings 7-Zip, there is often no SmartScreen prompt at all. That is a quirk of the extractor, not something a publisher should rely on.
- **SAC is the bigger risk for an unsigned app.** Users can click through SmartScreen; they cannot click through SAC, which blocks unsigned files with no per-app override.
- **Bundled DLLs under SAC.** SAC "signature checks apply to all executable files". An unpackaged app that ships unsigned third-party DLLs (for example an FFmpeg LGPL shared build) could have those DLLs blocked on SAC-enabled PCs even when the main exe is signed. So every PE file in the package, DLLs included, should be signed or come from a publisher with reputation. This is an inference from the wording; I did not test it.
- **What signing buys.** Even an OV certificate from day one (no EV premium) gives a named publisher, lets reputation carry across releases, and gets past SAC's unsigned rule. SmartScreen's "unrecognized app" prompt will still show on early releases.

### Gaps
- No official Microsoft announcement (blog post or date) for the 2024 EV change. The evidence is the current Learn page plus secondary sources.
- Whether SAC treats a validly signed but low-reputation file as allowed or blocked. The Learn wording only covers unsigned files; the SAC FAQ text I saw doesn't spell out the signed, unknown-reputation case.
- Whether winget-downloaded installers get MotW or a SmartScreen check. I found no source.

---

## 2. Certificate options and costs, for a developer who may be in India

### Takeaway
**Microsoft Artifact Signing (formerly Trusted Signing) is not available to a developer in India, as an individual or as an organization.** Individuals must be in the US or Canada, and the organization list covers 12 places, none of them India.
Realistic options from India:

| Option | Cost (as of 2026-12-01) | Notes |
|---|---|---|
| SignPath Foundation | Free | The certificate is issued to "SignPath Foundation", not you; strict OSS and process rules |
| Certum "Open Source Code Signing in the Cloud" | €49 on the shop page | Your name prefixed "Open Source Developer"; SimplySign cloud key, no token |
| Commercial IV/OV with a cloud HSM (e.g. SSL.com eSigner) | Around $129/yr for the certificate, plus the eSigner subscription | |

Since June 2023 every option needs hardware key storage (a token or a cloud HSM), and since March 2026 publicly trusted code-signing certificates are capped at 458 days. EV gives no SmartScreen advantage.

### Cited Findings

**Artifact Signing (Microsoft)**
- **Eligibility.** "Public Trust certificates are available to organizations in the United States, Canada, the European Union, the United Kingdom, Australia, New Zealand, Japan, South Korea, Singapore, Switzerland, Norway, and Israel. Individual developers must be located in the United States or Canada. These geographic restrictions do not apply to Private Trust certificates." — [Microsoft Learn: Quickstart, Set up Artifact Signing (updated 2026-11-20)](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart)
- **Individual identity validation:**
  - Identity details come from the Azure billing account, which must have Account Type *Individual*.
  - The legal name and address must match a government ID.
  - Verification runs through AU10TIX and Microsoft Entra Verified ID in Microsoft Authenticator.
  - City, state and country appear on the certificate.

  — [Microsoft Learn: Quickstart](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart)
- **Processing time.** Identity validation takes "from 1 to 30 business days (possibly longer if we need to request more documentation from you)". That figure is stated for organization/public validation. — [Microsoft Learn: Quickstart](https://learn.microsoft.com/en-us/azure/artifact-signing/quickstart)
- **Price.** "Starts at $9.99/month" (USD). — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)

  The official pricing page showed placeholder "$-" prices when fetched. It does show:
  - **Basic:** 5,000 signatures/month, 1 certificate profile of each type;
  - **Premium:** 100,000 signatures/month, 10 profiles of each type;
  - billing starts as soon as the account is created and is not prorated.

  — [Azure pricing: Artifact Signing](https://azure.microsoft.com/en-us/pricing/details/artifact-signing/)
- **No token; CI-friendly.** Microsoft describes Artifact Signing as needing "No hardware token required — integrates directly with CI/CD pipelines (GitHub Actions, Azure DevOps)". Its SmartScreen reputation "accumulates over time", so there is no instant trust. — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **Paid subscription.** A Microsoft Q&A thread says a paid Azure subscription is required (no free, trial or sponsored subscriptions). The answer appears AI-generated, so treat it with caution. — [Microsoft Q&A](https://learn.microsoft.com/en-us/answers/questions/6020935/artifact-signing)

**SignPath Foundation (free for OSS)**
- **Cost.** SignPath says that for OSS projects "our services are free of charge". — [signpath.org](https://signpath.org/)
- **Eligibility conditions** — [SignPath Foundation terms](https://signpath.org/terms):
  - an OSI-approved licence for all components, with no commercial dual-licensing;
  - no proprietary components, though "System Libraries" may be included;
  - the project is actively maintained;
  - the version to be signed is already released;
  - functionality is described on the download page.
- **Further conditions** — [SignPath Foundation terms](https://signpath.org/terms):
  - **SignPath Foundation is the publisher on the certificate**, not the project;
  - the signing team must own the repository;
  - only artifacts built from the team's own source may be signed (unsigned upstream binaries may be included in packages);
  - MFA is required for SignPath and for repository access;
  - there are Author, Reviewer and Approver roles, and **every release needs manual signing approval**;
  - binaries must be built verifiably from source, with product name and version metadata enforced;
  - installers must provide uninstallation;
  - a "Code signing policy" page or section is required on the home and download pages, with the attribution "Free code signing provided by SignPath.io, certificate by SignPath Foundation", team roles, and a privacy statement.
- **Discretion.** SignPath checks project "reputation and control" when it accepts a project, sets no numeric threshold, can reject at its discretion, and has no appeal process. Its terms note the code of conduct is still a draft. — [SignPath Foundation terms](https://signpath.org/terms)
- **Automated builds.** SignPath's product page says the build must be fully automated and integrated. — [SignPath for Open Source](https://about.signpath.io/product/open-source) (seen in a search snippet; the page failed to load on fetch)
- **Community view.** One GitHub discussion voices discomfort with SignPath placing all OSS projects under a single shared certificate identity. — [LegacyUpdate discussion #442](https://github.com/orgs/LegacyUpdate/discussions/442)

**Certum Open Source Code Signing (Poland, Asseco)**
- **Price and product.** "Open Source Code Signing in the Cloud" was listed at **€49.00** (the page showed gross and net both as €49.00) on 2026-12-01 — [Certum shop](https://shop.certum.eu/open-source-code-signing-on-simplysign.html).
  - Keys live in the SimplySign cloud (FIPS 140-2 Level 3 or CC EAL4+), so no physical card is needed.
  - It needs the SimplySign mobile app plus SimplySign Desktop.
  - Minimum key is RSA 3072.
  - Use is capped at 5,000 signatures/month.
  - The certificate subject is "natural person data prefixed with 'Open Source Developer' phrase".
- **Other listings.** Search snippets of Certum's category page also showed "Open Source Code Signing – code" from €69 gross and an "Open Source Code Signing – set" (card plus reader, courier delivery) from €359 gross / €69 net. These conflict with each other, so check the live shop. — [Certum code signing category](https://shop.certum.eu/code-signing.html); [Certum OSS set](https://shop.certum.eu/open-source-code-signing.html)
- **Activation.** The activation manual says the keys "will be saved on the virtual cryptographic card in the SimplySign cloud". — [Certum activation manual (PDF)](https://files.certum.eu/documents/manual_en/CS-Open_Source_Code_Signing_in_the_cloud_Certificate_activation.pdf)

**The CA/B Forum hardware-key rule and commercial OV/IV**
- **The rule.** Since 2023-06-01, subscriber private keys for publicly trusted code-signing certificates must be generated and kept in a hardware crypto module certified to FIPS 140-2 Level 2 or Common Criteria EAL4+, non-exportable, with OV requirements brought in line with EV. Cloud HSM services are allowed. — [Entrust blog (2022-09)](https://entrust.com/blog/2022/09/ca-browser-forum-updates-requirements-for-code-signing-certificate-private-keys/); [DigiCert (2022-07)](https://digicert.com/blog/improved-requirements-for-code-signing-key-protection); [AppViewX](https://www.appviewx.com/blogs/stronger-private-key-protection-for-code-signing-are-you-compliant-with-the-latest-ca-b-forum-requirements/)
- **Validity cap.** SSL.com says publicly trusted code-signing certificates are capped at **458 days from 2026-03-01**, and it began enforcing that on 2026-02-27. — [SSL.com eSigner pricing guide](https://ssl.com/guide/esigner-pricing-for-code-signing/)
- **SSL.com prices.** IV code signing is listed at **$129/yr** on SSL.com's eSigner page. Another SSL.com guide gives "from $64.50/yr" for OV/IV. eSigner (cloud HSM) is a separate tiered subscription, and the exact IV tier price wasn't visible. GitHub Actions use the eSigner CKA with `signtool`. — [SSL.com eSigner](https://ssl.com/esigner/); [SSL.com code-signing automation guide](https://ssl.com/guide/code-signing-automation/); [SSL.com eSigner pricing](https://ssl.com/guide/esigner-pricing-for-code-signing/)
- **A real-world OSS price.** Notepad++'s v8.8.7 release notes say its GlobalSign certificate cost **€647 for 3 years**. — [Notepad++ v8.8.7 news](https://www.notepad-plus-plus.org/news/v887-released)

  That multi-year price predates or ignores the 458-day cap above, so don't take multi-year pricing at face value for new purchases.

### Inferences
- **Cheapest routes from India.** The cheapest path to "signed with *my* name" is the Certum OSS cloud certificate (€49 at retrieval). The cheapest overall is SignPath Foundation (free), which comes with a shared publisher identity ("SignPath Foundation") and a manual-approval release process.
- **SignPath and this app's bundled runtime.** Whether SignPath accepts a self-contained WinUI 3 app depends on whether the bundled Windows App SDK / .NET runtime counts as "System Libraries" (both are Microsoft-published and largely MIT-licensed). The same question applies to bundled FFmpeg DLLs built by someone else, which may be included unsigned as upstream binaries but can't be signed by SignPath. This is an open eligibility question, not a verdict, and it interacts with the SAC DLL concern in section 1.
- **Reputation is per certificate.** Renewing or switching certificates may reset publisher reputation, and Microsoft advises a consistent identity. With certificates now capped at about 15 months, renewals will happen more often.
- **No EV.** Since EV gives no SmartScreen benefit (section 1), buying EV makes no sense for this use.

### Gaps
- **Artifact Signing "3-years-of-history" rule.** One aggregator says it was dropped after preview. Microsoft's quickstart doesn't mention it, so this is unverified.
- **Certum details:**
  - validity period and renewal price;
  - identity documents required;
  - whether it issues to Indian residents (very likely, but unconfirmed);
  - which tools sign in CI (SimplySign needs a desktop app and mobile-app codes, so fully unattended GitHub Actions signing may be awkward).
- **SignPath process:**
  - turnaround time;
  - application steps;
  - the exact GitHub Action. The apply page was empty and the product page failed to fetch. A "SignPath GitHub Action" is believed to exist but was not verified.
- **SSL.com total.** The exact all-in yearly cost for IV plus eSigner in USD.
- **Indian CAs.** Indian CAs (eMudhra and others) and their Microsoft-trusted code-signing prices were not researched.

---

## 3. Does the Microsoft Store avoid SmartScreen? Does a Store-signed MSIX help outside the Store?

### Takeaway
Yes. Apps installed from the Store are re-signed by Microsoft and "never subject to SmartScreen download warnings", and individual developer registration has been free since September 2025.
- **The catch:** the Store signs only MSIX/AppX packages. An MSI/EXE submission must already carry your own trusted Authenticode signature.
- **For this app:** packaging as MSIX for the Store gives free signing and no warnings for Store users, but doesn't help the GitHub Releases download.

### Cited Findings
- **Store apps get no warning.** "The simplest way to avoid SmartScreen warnings is to publish through the Microsoft Store. Store-distributed apps are signed by a Microsoft certificate and are never subject to SmartScreen download warnings." Store apps "are re-signed by Microsoft and carry full reputation." — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
- **Free registration.** Individual developer registration is free (no payment for individuals using a personal Microsoft account), per Microsoft's Windows Developer blog of 2025-09-10. — [Windows Developer Blog](https://blogs.windows.com/windowsdeveloper/2025/09/10/free-developer-registration-for-individual-developers-on-microsoft-store/)
- **Who signs what.** The Store signs MSIX/AppX automatically. MSI/EXE submissions must be signed by the developer with a certificate chaining to the Microsoft Trusted Root Program; self-signed isn't accepted. — [Microsoft Learn: Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options); [Microsoft Q&A on Store and code signing](https://learn.microsoft.com/en-us/answers/questions/2287052/microsoft-store-electronjs-and-code-signing-requir)

  The search summary noted the Learn comparison table rendered badly, so re-check the "App package requirements for MSI/EXE" page.
- **winget can install Store apps.** winget has an `msstore` source, so a Store listing is also installable by command line. (General knowledge: the winget docs reference `--source msstore`. I didn't fetch a page for this; treat it as unverified.)

### Inferences
- **Store MSIX for an unpackaged app.** Shipping the unpackaged WinUI 3 app as a Store MSIX would need MSIX packaging (packaged, or packaged with external location). That changes deployment: install location, identity, and possibly the auto-HDR registry and settings paths. This is a real engineering cost, not just a distribution switch.
- **Store-signed MSIX outside the Store.** Hosting the Store's own signed MSIX on GitHub isn't a normal supported channel, since the Store re-signs at publish time and the developer doesn't receive that file. It shouldn't be counted on.

### Gaps
- I found no source that answers whether a Store-signed MSIX installed outside the Store (sideloaded) is supported or avoids SmartScreen.
- Store certification rules for an app that plays user-supplied stream URLs, or relates to Stremio add-ons, were not researched.

---

## 4. winget: publishing to microsoft/winget-pkgs

### Takeaway
- **How to submit.** Use `wingetcreate new` (or the `YAMLCreate.ps1` script) to open a PR against microsoft/winget-pkgs, with manifests under `manifests/<letter>/<Publisher>/<App>/<version>`.
- **What's checked.** Automated validation covers the hash, URL reputation and domain, Defender and multi-AV scans, and a silent install/uninstall test, followed by moderator review.
- **Installer formats.** GitHub Release download URLs are fine (Microsoft's own example uses one). A zip with `NestedInstallerType: portable` is supported, which suits an unpackaged, self-contained app.
- **Signing.** Only MSIX must be signed; the submission expectations list no signing requirement for other types.
- **Automation.** Later releases can be automated with winget-releaser (Komac) or `wingetcreate update --submit` in GitHub Actions, but the first version must be submitted by hand.

### Cited Findings
- **Tools.** `winget install wingetcreate`, then `wingetcreate new`, which offers to submit the PR automatically. `Tools/YAMLCreate.ps1` in winget-pkgs is an alternative. — [Microsoft Learn: Create your package manifest (ms.date 2026-09-14)](https://learn.microsoft.com/en-us/windows/package-manager/package/manifest)
- **Required fields.** The minimal manifest needs PackageIdentifier, PackageVersion, PackageLocale, Publisher, PackageName, License, ShortDescription, and Installers (Architecture, InstallerType, InstallerUrl, InstallerSha256), with ManifestVersion 1.12.0. Multi-file manifests (version, defaultLocale, installer) are recommended. — [Microsoft Learn: manifest](https://learn.microsoft.com/en-us/windows/package-manager/package/manifest)
- **GitHub Release URLs.** Microsoft's own example manifest uses a GitHub Releases URL (`https://github.com/microsoft/terminal/releases/download/v1.6.10571.0/...msixbundle`). — [Microsoft Learn: manifest](https://learn.microsoft.com/en-us/windows/package-manager/package/manifest)
- **Silent install.** "All tools must support a silent install. If you have an executable that does not support a silent install, then we cannot provide that tool at this time." For Nullsoft and Inno the client sets silent switches automatically; the common switches are MSI `/q`, Inno `/SILENT` or `/VERYSILENT`, and NSIS `/S`. — [Microsoft Learn: manifest](https://learn.microsoft.com/en-us/windows/package-manager/package/manifest)
- **Installer types** — [winget-pkgs schema 1.12.0 installer.md](https://raw.githubusercontent.com/microsoft/winget-pkgs/master/doc/manifest/schema/1.12.0/installer.md):
  - MSIX, MSI and exe, with Inno, Nullsoft, WiX and Burn as recognised exe families;
  - **portable** (supported since winget 1.3);
  - **zip** (supported since winget 1.5; the 2023 winget 1.4 blog announced zip support);
  - font (since 1.12).

  Also: [Windows Package Manager 1.4 blog (2023-01-23)](https://devblogs.microsoft.com/commandline/windows-package-manager-1-4/)
- **Zip fields.** For archives, `NestedInstallerType` and `NestedInstallerFiles` (each with a `RelativeFilePath`) are required. Only one nested installer is allowed unless `NestedInstallerType` is `portable`. `PortableCommandAlias` (adds a PATH alias) is valid only for portable. — [winget-pkgs schema 1.12.0 installer.md](https://raw.githubusercontent.com/microsoft/winget-pkgs/master/doc/manifest/schema/1.12.0/installer.md)
- **Signing rules.** "MSIX installers must be signed to be included in the community repository" (SignatureSha256 is recommended for MSIX). — [winget-pkgs schema 1.12.0 installer.md](https://raw.githubusercontent.com/microsoft/winget-pkgs/master/doc/manifest/schema/1.12.0/installer.md)

  The submission expectations list a valid schema, safe URLs, virus-free binaries, correct install and uninstall for admin and non-admin users, non-interactive install, accurate metadata, and "installer comes directly from the publisher's website". **There is no code-signing requirement for non-MSIX installers.** — [Microsoft Learn: Submit your manifest to the repository](https://learn.microsoft.com/en-us/windows/package-manager/package/repository)
- **Validation pipeline** — [Microsoft Learn: Submit your manifest](https://learn.microsoft.com/en-us/windows/package-manager/package/repository):
  - automated checks, then manual review by a moderator;
  - labels include Error-Hash-Mismatch, Validation-Unattended-Failed (not silent), Validation-Indirect-URL (redirectors not allowed), Validation-Domain / Validation-Unapproved-URL (the installer must come from the ISV's release location), Validation-Defender-Error, and Binary-Validation-Error (a multi-AV "Installers Scan"; PUA detections that vendors won't clear mean rejection);
  - Needs-Author-Feedback PRs auto-close after 10 days without a response;
  - one package version per PR;
  - "Microsoft reserves the right to refuse a submission for any reason."
- **Local testing.** Run `winget validate <path>` and `Tools\SandboxTest.ps1 <manifest>` before submitting. — [Microsoft Learn: Submit your manifest](https://learn.microsoft.com/en-us/windows/package-manager/package/repository)
- **wingetcreate in CI.** The CI form is `wingetcreate update <PackageId> -u <urls> -v <version> -t <PAT> --submit`. It needs a **classic PAT with `repo` scope**, or the `WINGET_CREATE_GITHUB_TOKEN` environment variable. — [microsoft/winget-create README](https://github.com/microsoft/winget-create)
- **winget-releaser.** This GitHub Action (Komac-based) creates manifests for a new release and opens the PR — [vedantmgoyal9/winget-releaser](https://github.com/vedantmgoyal9/winget-releaser):
  - **at least one version must already exist in winget-pkgs**;
  - the release must be published, not a draft;
  - it needs a **classic PAT with `public_repo`** (`workflow` recommended; fine-grained PATs unsupported);
  - the winget-pkgs fork must sit under the same account (or set `fork-user`);
  - the default `installers-regex` is `.(exe|msi|msix|appx)(bundle){0,1}$`, which **does not match `.zip`**, so set it explicitly for a zip release;
  - the licence is AGPL-3.0, and the README example uses `@main`.
- **Token scopes conflict.** wingetcreate's README says `repo`; winget-releaser's says `public_repo`. — [winget-create](https://github.com/microsoft/winget-create); [winget-releaser](https://github.com/vedantmgoyal9/winget-releaser)

### Inferences
- **Two ways to package this app for winget:**
  - **(a)** A **zip** with `NestedInstallerType: portable` pointing at `Marquee.exe`. This is simplest and needs no installer, but winget's portable handling doesn't create Start-menu shortcuts the way an installer does, and a self-contained WinUI 3 app ships hundreds of files in one folder.
  - **(b)** An **Inno Setup or WiX/MSI** installer with silent switches. This is the more conventional choice, used by ShareX, MPC-HC and Notepad++ (section 5).
- **Signing for winget.** Unsigned zips and exes are, on current evidence, acceptable to winget-pkgs (MSIX is the only type with a stated signing requirement). This is inferred from the absence of a rule, and AV/Defender heuristics in the Binary-Validation step may be harsher on unsigned binaries.
- **Workflow.** Submit version 1 manually with `wingetcreate new`, then add winget-releaser or `wingetcreate update --submit` on `release: published`.
- **Release URLs.** Keep release assets at stable, versioned GitHub Release URLs (no redirectors or "latest" links), and never re-upload an asset under the same name, or the hash will mismatch.

### Gaps
- **Review times.** Typical PR review and merge times for new packages vs updates; the official docs give none.
- **Shortcuts for portable zips.** Whether winget's portable/zip install creates Start-menu shortcuts, and how it handles a multi-file self-contained app folder (symlink vs PATH, ArchiveBinariesDependOnPath).
- **MotW on winget downloads.** Whether winget-installed binaries carry MotW or trigger SmartScreen or SAC.
- **winget-releaser version.** I couldn't see a pinned release tag for winget-releaser.

---

## 5. What popular open-source Windows apps do

### Takeaway
Most popular OSS players and tools publish to winget with a conventional **installer**: Inno (ShareX, MPC-HC, mpv build), Nullsoft (OBS, Stremio), WiX/MSI (Notepad++) or Burn (PowerToys). Almost all point at **GitHub Releases** URLs.
Notepad++'s 2025 story shows what signing costs and how the options compare for a small OSS project:
- it ran unsigned after its certificate expired;
- it then tried a self-signed CA;
- it then bought a GlobalSign certificate at €647 for 3 years.

### Cited Findings
- **Live `winget show` data.** Output from `winget show --id <id> -e --source winget`, run locally on 2026-12-01 (primary data from the winget source):

  | Package | Version | Installer type | Installer URL host |
  |---|---|---|---|
  | ShareX.ShareX | 22.5.0 | inno | github.com/ShareX/ShareX/releases |
  | Microsoft.PowerToys | 0.102.3101 | burn | github.com/microsoft/PowerToys/releases |
  | Notepad++.Notepad++ | 8.9.9.1 | wix (MSI) | github.com/notepad-plus-plus/.../releases |
  | OBSProject.OBSStudio | 33.0.3 | nullsoft | github.com/obsproject/obs-studio/releases |
  | clsid2.mpc-hc | 2.8.5 | inno | github.com/clsid2/mpc-hc/releases |
  | shinchiro.mpv | 0.42.0 | inno | a third-party repo's GitHub releases (a community-packaged installer, not shinchiro's own) |
  | Stremio.Stremio | 4.4.181 | nullsoft | dl.strem.io (vendor CDN, publisher "Smart Code Ltd") |
  | Files-Community.Files | — | — | not found under that ID; the correct ID wasn't checked |
- **Notepad++'s certificate history:**
  - its DigiCert certificate expired in May 2025 and v8.8.2 shipped without a certificate — [Notepad++ news: 8.8.2 without certificate](https://notepad-plus-plus.org/news/8.8.2-available-in-1-week-without-certificate);
  - v8.8.3 used a self-signed CA certificate — [Notepad++ v8.8.3 news](https://www.notepad-plus-plus.org/news/v883-self-signed-certificate);
  - v8.8.7 shipped with a GlobalSign-issued certificate, described as "647 € for 3 years" — [Notepad++ v8.8.7 news](https://www.notepad-plus-plus.org/news/v887-released).
- **SignPath's HSM model.** SignPath (the commercial service) also stores purchased EV/OV certificates on its HSM, so they can be used without tokens. — [SignPath knowledge base: Windows platform](https://signpath.io/knowledge-base/windows-platform)

### Inferences
- **Release URLs.** Using GitHub Releases as the InstallerUrl host is the norm, and that's what winget's "directly from the publisher's release location" rule expects for a GitHub-hosted project.
- **Installer type.** None of the media players sampled ship a portable zip as their winget installer; all use an installer exe. That suggests Inno Setup is the low-friction choice for a player that wants file associations and Start-menu entries.

### Gaps
- **Signing status per app.** I did not verify (through signature inspection or a source) whether ShareX, OBS, MPC-HC, the mpv builds, Files or Stremio sign their Windows binaries, or with which CA. That needs `Get-AuthenticodeSignature` on the actual installers, or project statements.
- **Files.** The Files app's winget ID and its distribution model (Store vs sideload, signing) were not checked.
- **SignPath users.** Which well-known OSS Windows apps use SignPath Foundation; the signpath.org "Projects" list wasn't retrieved.
