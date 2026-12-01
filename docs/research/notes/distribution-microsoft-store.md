# Publishing a free, open-source WinUI 3 / .NET 10 media player to the Microsoft Store (as of December 2026)

Researched 2026-12-01. Sources are mostly Microsoft Learn pages updated in 2026; older items are flagged.

---

## 1. Developer account: cost, eligibility, verification, individual vs company

### Takeaway
Registration is **free for both Individual and Company accounts** as of late 2026, but only through the new entry point at storedeveloper.microsoft.com. Individuals became free in September 2025 and companies in May 2026. An Individual account signs in with a personal Microsoft account and verifies with a government ID plus a selfie. It is meant for non-commercial, hobby or personal publishing, which fits a free OSS player. An account cannot be converted from Individual to Company later.

### Cited Findings
- Sep 10, 2025: "individual developers can now publish apps to the Microsoft Store without paying any onboarding fees". No credit card is needed. The offer covers "nearly 200 markets worldwide", and identity verification is "supported in all markets worldwide". — [Windows Developer Blog, 2025-09-10](https://blogs.windows.com/windowsdeveloper/2025/09/10/free-developer-registration-for-individual-developers-on-microsoft-store/)
- The same post says the individual flow is to sign in with a personal Microsoft account, then complete lightweight ID verification by "scanning a valid government-issued ID and your selfie". The profile is auto-filled, and Partner Center access follows. — [Windows Developer Blog, 2025-09-10](https://blogs.windows.com/windowsdeveloper/2025/09/10/free-developer-registration-for-individual-developers-on-microsoft-store/)
- May 7, 2026: "The $99 onboarding fee for company developer accounts has been removed". Companies can now sign up with Microsoft Entra ID, verify with a D-U-N-S number or business documents, and verify employment through a domain email. Verification appeals are limited to three attempts. — [Windows Developer Blog, 2026-05-07](https://blogs.windows.com/windowsdeveloper/2026/05/07/publish-to-microsoft-store-as-a-company-now-with-free-registration-and-faster-onboarding/)
- The official "open a developer account" page (updated 2026-10-29) says "there are **no registration fees** for either account type".
  - The new flow must start at https://storedeveloper.microsoft.com. "Other paths (e.g. direct via Partner Center, Xbox, or Visual Studio) will show the legacy flow."
  - The Individual steps are: sign in with an MSA, verify with a "government-issued ID and selfie", and "Capture your ID and selfie on mobile".
  - "Individual developer accounts must use a personal Microsoft account."
  - "Changing a developer account from Individual to Company is **not** supported."
  - Microsoft says the ID data is used only for verification, though it "may retain non-PII data like Publisher name and country".
  - Source: [Microsoft Learn: Open a developer account](https://learn.microsoft.com/windows/apps/publish/partner-center/opening-a-developer-account)
- The same page defines who should choose Individual: "Independent developers whose distribution of apps through the Store is **not in relation to their business, trade, or profession**", "Small scale creators producing content for non-commercial purposes", and people building apps as a "hobbyist, amateur, school, or personal project". Freelancers publishing "in relation to their business, trade, or profession" should choose Company. — [Microsoft Learn: Open a developer account](https://learn.microsoft.com/windows/apps/publish/partner-center/opening-a-developer-account)
- Company verification runs mandatory due diligence first, then business and employment verification. Manual review "typically take[s] 2–5 business days". Personal email domains (Gmail and similar) are not accepted for company verification. — [Microsoft Learn: Open a developer account](https://learn.microsoft.com/windows/apps/publish/partner-center/opening-a-developer-account)
- Store Policies 7.20, §10.5:
  - "Company accounts must be used for organizations, businesses, and any person acting in relation to their trade or profession. Individual accounts are usually appropriate for a single developer working on their own."
  - A Company account is also required "if a reasonable consumer would interpret your application or publisher name to be that of a business entity".
  - Company accounts must show support contact info on the product page in some regions.
  - Source: [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- Policy §10.2.6 names cases that must use a Company account (crypto wallets and trading). None applies to a media player. — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- For MSI/EXE apps, "All the users added to your developer account in Partner Center can submit EXE or MSI apps... The roles and permissions set for account users do not currently apply to EXE or MSI apps." — [Microsoft Learn: Create an MSI/EXE app submission](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission)

### Inferences
- A solo, free, non-commercial OSS player fits the Individual definition. The account costs nothing, and the publisher will be the developer's own (verified) name. Choose a neutral **app** name so that it does not read like a company name, which could trigger the "reasonable consumer" Company requirement.
- Because Individual-to-Company conversion is impossible, decide now whether the project might ever move under an organisation (for example a foundation or LLC). If it might, consider registering a free Company account later. Moving a product between accounts was not researched; see Gaps.
- One press source says "200+ markets" and the official blog says "nearly 200". Either way, the major markets (US, EU, UK, India and others) appear to be covered, but I found no per-country list.

### Gaps
- I found no official list of which countries support the free Individual flow, only the blog's "nearly 200 markets". The owner should confirm that their country appears in the storedeveloper.microsoft.com flow.
- I found no source on how long Individual ID verification takes, or what happens when it fails (appeals, retries).
- I did not research transferring an app between developer accounts (Individual → Company).

---

## 2. Route 1: MSIX package submission

### Takeaway
MSIX is Microsoft's recommended route and the cheapest one. The Store re-signs the package with a Microsoft certificate after certification, so **no certificate is needed**. It also hosts the package on its CDN for free, updates the app automatically (Windows checks every 24 hours), supports package flights and private audiences, and **automatically handles the Windows App SDK framework dependency** for Store-distributed apps. The cost to Marquee is moving from unpackaged to packaged, with all the behaviour changes MSIX brings.

### Cited Findings
- On signing, "Your MSIX and AppX packages don't have to be signed with a certificate rooted in a trusted certificate authority when submitting to the Microsoft Store. The Microsoft Store will automatically re-sign your MSIX/AppX packages with a Microsoft certificate during the publishing process after your app passes certification." No .pfx, USB token or HSM is needed, and "The Store replaces any existing signature." — [Microsoft Learn: MSIX app package requirements (updated 2026-08-24)](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)
- On package identity, the manifest "must include some specific info about your account and your app", which comes from "View app identity details" in Product management. Values "are case-sensitive. Spaces and other punctuation must also match." When packaging in Visual Studio, signing in with the developer account fills these values in automatically. — [Microsoft Learn: MSIX app package requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)
- Submission starts by "reserving a name" for the app in Partner Center. — [Microsoft Learn: Create an app submission (MSI/EXE; MSIX is the same first step)](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission)
- On versioning, "the last (fourth) section of the version number is reserved for Store use and must be left as 0". The Store always serves the highest applicable version. Rolling back means re-submitting an older package, but users who already updated keep the newer one. — [Microsoft Learn: MSIX app package requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)
- Microsoft recommends uploading a `.msixupload`, which carries an `.appxsym` symbol file for crash analytics in Partner Center. The size limit is 25 GB per package or bundle. — [Microsoft Learn: MSIX app package requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)
- Microsoft's MSIX vs Win32 comparison table:
  - MSIX: "Hosting – Complimentary, provided by Microsoft"; "Code signing – Complimentary"; "Auto-Updates – The OS will automatically check updates every 24 hours"; S-Mode supported; "Publish as Private Application – Available"; "Package Flighting – Available"; Windows 11 backup and restore can reinstall the app automatically.
  - Unpackaged EXE/MSI: none of these.
  - Source: [Microsoft Learn: How to distribute your Win32 app through Microsoft Store (updated 2026-07-11)](https://learn.microsoft.com/en-us/windows/apps/distribute-through-store/how-to-distribute-your-win32-app-through-microsoft-store)
- On the Windows App SDK dependency:
  - WinUI templates add a `PackageDependency` on the WinAppSDK Framework package. "That package dependency ensures that the Framework package is installed when your app is deployed."
  - The Deployment API deploys the Main package, "which enables automatic updates to the Framework package from the Microsoft Store".
  - "For packaged apps that are *not* distributed through the Store, you as the developer are responsible for distributing the Framework package." By implication, the Store does this for Store-distributed apps.
  - VCLibs is a prerequisite framework dependency.
  - Source: [Microsoft Learn: WinAppSDK deployment guide for framework-dependent packaged apps (updated 2026-11-20)](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/deploy-packaged-apps)
- The same page notes "Only packaged apps that are full trust or that have the packageManagement restricted capability" may use the Deployment API to install Main and Singleton packages. — [Microsoft Learn: WinAppSDK deployment guide for packaged apps](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/deploy-packaged-apps)
- The Sep 2025 and May 2026 Store blogs repeat that MSIX gets Microsoft hosting, free signing and automatic updates, and that Win32 apps can be published "without modifying existing code". — [Windows Developer Blog, 2025-09-10](https://blogs.windows.com/windowsdeveloper/2025/09/10/free-developer-registration-for-individual-developers-on-microsoft-store/); [Windows Developer Blog, 2026-05-07](https://blogs.windows.com/windowsdeveloper/2026/05/07/publish-to-microsoft-store-as-a-company-now-with-free-registration-and-faster-onboarding/)
- Microsoft recommends running the Windows App Certification Kit (WACK) before submitting. — [Microsoft Learn: MSIX app package requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)
- The OSS file manager Files (MIT) is an example of a separate sideload build. It ships an MSIX through the Store and also a separately downloadable sideload MSIX bundle with its dependencies (VCLibs, Windows App Runtime).
  - Its self-update for sideloaded builds relies on the `packageManagement` capability, which "is removed from the Store build to avoid certification issues".
  - The Store build and the sideload build install separately.
  - Source: [Files docs: updates](https://files.community/docs/contributing/updates); [Files install docs](https://c170c33b.files-website-cml.pages.dev/docs/getting-started/install)

### Inferences
- **Marquee must become a packaged app for this route.** Single-project MSIX in a WinUI 3 project is the standard way to do that.
  - Expect MSIX side effects: filesystem and registry virtualisation for AppData writes, and a different install location.
  - Expect a full-trust desktop app to declare `runFullTrust`. Microsoft templates add it by default; Store treatment of `runFullTrust` was not verified here.
  - The logs under `%LOCALAPPDATA%\Marquee\logs`, the crash-safe auto-HDR restore state, and any `.m3u`/protocol file associations all need checking under packaged identity. This is inference from general MSIX behaviour, not sourced here.
- Framework-dependent WinAppSDK is the natural fit for the Store, since the Store installs and updates the WinAppSDK framework. That would let the MSIX stop bundling the WinAppSDK runtime and shrink. Whether to keep .NET self-contained inside the MSIX is a separate choice. FFmpeg DLLs ship inside the package either way.
- Following the Files pattern, a GitHub-release sideload MSIX would need the owner's own signing certificate, because the Store's free signing covers only Store-delivered packages.
- Package flights let beta testers get pre-release builds through the Store, which suits owner-in-the-loop checks for DV and Atmos.

### Gaps
- I did not fetch the Partner Center pages on package flights or private audiences, beyond Microsoft's comparison table saying they exist.
- I did not verify whether the Store needs a justification for the `runFullTrust` restricted capability for WinUI 3 desktop apps. My general knowledge says it is routine, but that is unsourced.
- I found no source on whether a self-contained WinAppSDK (`WindowsAppSDKSelfContained=true`) MSIX is accepted or recommended for the Store.

---

## 3. Route 2: Win32 submission with an EXE or MSI installer

### Takeaway
The installer must sit at an immutable, versioned HTTPS URL (GitHub Releases works), be offline and silent, and have **every PE file Authenticode-signed by the developer** with a certificate chaining to a Trusted Root Program CA. **The Store does not re-sign it**, and the app has to update itself. For an individual outside the US and Canada that means a paid OV certificate (about $150–300 a year) unless SignPath Foundation's free OSS signing is granted.

### Cited Findings
- **Policy 10.2.9** (Store Policies v7.20) applies to non-gaming products that submit an HTTPS download URL:
  - "The installer binary may only be an .msi or .exe."
  - "The binary and all of its Portable Executable (PE) files must be digitally signed with a code signing certificate that chains up to a certificate issued by a Certificate Authority (CA) that is part of the Microsoft Trusted Root Program."
  - "You must submit a versioned download URL in Partner Center. The binary associated with that URL must not change after submission."
  - "Whenever you have an updated binary to distribute, you must provide an updated versioned download URL... You are responsible for maintaining and updating the download URL."
  - "Initiating the install must not display an installation user interface (i.e., silent install is required), however a User Account Control (UAC) dialog is allowed."
  - "The installer is a standalone installer and is not a downloader stub/web installer."
  - "Your product may only be made available to PC devices."
  - Source: [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- Policy 10.4.4: such products "must not take an unreasonable amount of time to download and must not have an unreasonably low installation success rate." — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- The MSI/EXE requirements page restates the 10.2.9 rules. It adds "Package version numbering for Win32 is not supported through the Store", "Installer must not change after submission or bundle unrelated software", and "the installer must be hosted on your own infrastructure or CDN". — [Microsoft Learn: MSI/EXE app package requirements (updated 2026-08-24)](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/app-package-requirements)
- Signing and hosting responsibilities:
  - "If you're submitting a Win32 MSI or EXE installer to the Store (rather than an MSIX package), Microsoft does not re-sign your installer... self-signed certificates are not accepted."
  - The Store MSI/EXE row reads: "No SmartScreen prompts during Store install (UAC may still appear)".
  - Sources: [Microsoft Learn: Code signing options (updated 2026-11-10)](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options); [MSIX app package requirements](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/app-package-requirements)
- The Packages page fields are Package URL, Architecture, and Installer parameters ("Support for silent install is required. Other parameters are optional"), plus Language and App type (EXE or MSI). The Store listing requires "Applicable license terms" (up to 10,000 characters). — [Microsoft Learn: Create an MSI/EXE app submission](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission)
- On updates and features:
  - "Auto-Updates – The application is responsible for managing its own auto-updates."
  - Hosting: "Publishers are responsible for hosting and associated costs."
  - Package flighting, private application and S-mode are "Not Available".
  - After a Windows 11 backup and restore, "Start Menu icons will be restored but will point to the Microsoft Store product page".
  - The installer "should only install the product intended by the user."
  - Source: [Microsoft Learn: How to distribute your Win32 app through the Store](https://learn.microsoft.com/en-us/windows/apps/distribute-through-store/how-to-distribute-your-win32-app-through-microsoft-store)
- Policy 10.2.3: the product "must not offer to install secondary software that is not developed by you and does not enhance the functionality of your product." — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- Certificate options for the developer's own Authenticode signing:
  - **Azure Artifact Signing** (formerly Trusted Signing) costs about $9.99/month. It is available to "Individual developers... USA and Canada only" and to organisations in the USA, Canada, EU and UK. The comparison table marks it "Store eligible ❌ No". That mark refers to its non-Store purpose; whether its certificates satisfy 10.2.9 was not stated.
  - **OV certificates** cost $150–300 a year. Since June 2023 they need an HSM or hardware token.
  - **EV certificates** cost $400+ a year and are "no longer recommended for SmartScreen".
  - **SignPath Foundation** offers "free code signing for qualifying open-source projects... OV-level certificate signing through a managed pipeline".
  - Source: [Microsoft Learn: Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)
- Updates to an MSI/EXE listing are made from the app's overview page under "Update app" in Partner Center. The [Store submission API for MSI/EXE](https://learn.microsoft.com/en-us/windows/apps/publish/store-submission-api) and GitHub Actions can automate this for both MSIX and MSI/EXE. Updates appear after certification. — [Microsoft Learn: Publish update (MSI)](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/publish-update-to-your-app-on-store); [msstore CLI GitHub Actions](https://learn.microsoft.com/en-my/windows/apps/publish/msstore-dev-cli/github-actions)
- OBS Studio shows the risk of a lagging Store installer. Its Store entry is an EXE-type package whose manifest pins version 32.0.1 under publisher "OBS Project". A third-party install guide says that is "several releases behind" (the current build is 32.2.x) and tells users to run Help > Check for Updates after a Store install. — [Store package manifest XPFFH613W8V6LV](https://storeedgefd.dsx.mp.microsoft.com/v9.0/packageManifests/XPFFH613W8V6LV?Market=PL); [obs-studio-app.github.io guide (third-party)](https://obs-studio-app.github.io/install-obs-studio-windows.html); [Softpedia OBS listing](https://www.softpedia.com/get/Multimedia/Video/Other-VIDEO-Tools/OBS-Studio.shtml)
- A Microsoft Q&A community answer about MSIX says Store updates are Store-orchestrated, and that there is no supported way to run a fully service-driven self-update inside the Store/MSIX model. This is a secondary source. — [Microsoft Q&A](https://learn.microsoft.com/en-us/answers/a/12761064)

### Inferences
- **Per-user vs per-machine:** none of the docs I read says the Store requires one or the other. The rules are only that install is silent and UAC is allowed. A per-user installer (for example Inno Setup with `PrivilegesRequired=lowest`, run with `/VERYSILENT`) avoids UAC and suits a self-contained app. This is inference from the "UAC dialog is allowed" wording.
- **Updates:** with an EXE listing, Marquee needs its own updater (for example a GitHub Releases check). Every release also needs a new versioned URL submitted to Partner Center and re-certified. Without that, the Store listing serves an old installer, as with OBS.
- **Cost:** for an individual developer outside the US and Canada, the EXE route needs a paid OV certificate or a successful SignPath Foundation application. **MSIX needs nothing.** Inside the US or Canada, Artifact Signing at about $120 a year is the cheap option, but I did not confirm that its certificates chain to a Trusted Root Program CA in a way the Store accepts for 10.2.9.
- Signing "all of its PE files" means every bundled FFmpeg DLL and every .NET or WinAppSDK native DLL in the self-contained payload must be signed, not only the setup.exe. With a self-contained .NET plus WinAppSDK app that is hundreds of files. Microsoft-shipped runtime DLLs are already Microsoft-signed, but the FFmpeg builds (LGPL DLLs) are typically unsigned and would need signing by the developer. This is inference; confirm against the build output.

### Gaps
- I found no official Microsoft statement on whether a Store-installed EXE app that updates itself conflicts with the Store listing, for example version detection or "update available" prompts.
- I found no explicit statement on per-user vs per-machine requirements or preferences for EXE/MSI submissions.
- I did not confirm whether Azure Artifact Signing certificates are accepted for 10.2.9. Its chain goes to a Microsoft-operated CA, so likely yes, but the doc's "Store eligible ❌" column is ambiguous.

---

## 4. Certification policies that apply to this app (Store Policies v7.20)

### Takeaway
Under Store Policies **v7.20** (effective 22 Oct 2026), the clauses that bite for Marquee are: a privacy policy URL that is mandatory for all Win32/Desktop Bridge apps (§10.5.1); user consent plus supported APIs for changing Windows settings, which hits auto-HDR (§10.2.8); disclosure of the Stremio dependency at the start of the description (§10.2.4); the IP and illegal-activity rules, where "content" includes "anything... the product connects to" (§11.2/§11.8); and the IARC questionnaire (§11.11).

### Cited Findings
- **Version:** "Document version: 7.20. Publish date: September 15, 2026. Effective date: October 22, 2026." — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.5.1 Privacy:** "If your product accesses, collects or transmits Personal Information... you must maintain a privacy policy... by entering the privacy policy URL in Partner Center." Crucially, "**Product types that inherently have access to Personal Information must always have privacy policies. These include, but are not limited to, Desktop Bridge and Win32 products.**" — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- The MSI/EXE submission form asks "Does this product access..." and marks the privacy policy URL "Only required if you answered yes". This conflicts with §10.5.1's "always" for Win32 products. Treat the policy as binding. — [Microsoft Learn: Create an MSI/EXE app submission](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission) vs [Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.2.8 Windows settings:** "You are required to use supported methods and must obtain user consent to change any user's Windows settings, preferences, settings UI, or modify the user's Windows experience in any way. Unsupported methods include but are not limited to use of accessibility APIs or undocumented or unsupported APIs in unsupported ways." — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.2.4 Dependencies:** "Your product may depend on non-integrated software (such as another product, module, or service) to deliver its primary functionality if you disclose the dependency at the beginning of the description in metadata." — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.2.3:** no malware, and the product must not "offer to install secondary software that is not developed by you and does not enhance the functionality of your product." — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.1.5:** with consent, a product may enable acquisition of "Other products published by you" through the Store, and of "Add-ons or extensions... that enhance the functionality of the product". — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.1.1 Metadata:**
  - Metadata must describe "any important limitations".
  - The product "must not in any way attempt to mislead customers as to its... relationship to other products".
  - The name must be unique, without keyword stuffing.
  - "The value proposition of your product must be clear during the first run experience."
  - Source: [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.1.2 / §10.3:** the product "must be fully functional". It must be testable: "If your product requires access to a server, the server must be functional." Certification notes can carry instructions. — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.2.2:** no dynamic inclusion of code that changes described functionality. — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.2.7:** the product must "cleanly uninstall". — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **Content scope:** "Content means the product name... and **anything that's delivered from a server or that the product connects to**." — [Microsoft Store Policies v7.20, Content Policies preamble](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§11.2 IP:** all content "must be either originally created by the application provider, appropriately licensed from the third-party rights holder, used as permitted by the rights holder, or used as otherwise permitted by law." There is an online form for IP infringement complaints. — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§11.8 Illegal Activity:** "Your product must not contain content or functionality that encourages, facilitates or glamorizes illegal activity in the real world." — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§10.1.6** (storefronts only): "If your product uses, accesses, monetizes access to, or displays content from a third-party service, ensure that you are specifically permitted to do so under the service's terms of use." This applies to storefront apps, but it shows Microsoft's stance. — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§11.1:** metadata such as screenshots may contain only content "that would merit a rating of PEGI 12, ESRB EVERYONE 10+, or lower". — [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- **§11.11 Age ratings:**
  - "You must obtain an age rating for your product when you submit it... accurately completing the International Age Rating Coalition (IARC) rating questionnaire."
  - §11.11.3: if the product "provides content (such as user-generated, retail or other web-based content) that might be appropriate for a higher age rating than its assigned rating, you must enable users to opt in... by using a content filter or by signing in with a pre-existing account."
  - Source: [Microsoft Store Policies v7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- The IARC questionnaire runs inside Partner Center. The first question picks a category, and later questions depend on it. "we share your publisher display name and email address with IARC". An existing IARC ID from another storefront can be reused. A rating can make an app "inappropriate for a particular country", and appeals go through IARC. — [Microsoft Learn: Age ratings (updated 2026-08-23)](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/age-ratings)
- The IARC questionnaire is only available through participating storefronts' portals. IARC "interactive elements" include a notice that an app gives unrestricted access to the internet. — [IARC FAQ](https://globalratings.com/faq/); [USK: IARC](https://usk.de/en/?p=1723608)
- **Open-source licence display:** the Store listing has a required "Applicable license terms" field (up to 10,000 characters) and an optional "Copyright and trademark info" field (up to 200 characters). — [Microsoft Learn: Create an MSI/EXE app submission](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msi/create-app-submission)
- **Context on the streaming-add-on ecosystem:**
  - Kodi's Xbox Store listing vanished in 2017 and was later restored. — [Windows Central: Kodi vanished](https://www.windowscentral.com/kodi-has-vanished-store-xbox-one); [Windows Central: Kodi returns](https://www.windowscentral.com/kodi-makes-its-xbox-one-return-following-store-removal)
  - A Portuguese tech site reports that Stremio disappeared from Google Play. This is secondary, and I did not verify it against a primary source. — [4gnews.pt](https://4gnews.pt/stremio-desapareceu-da-google-play-store-e-agora/)
- **Open-source media players that use the Store as their main channel:** Screenbox (GPL-3.0, LibVLC-based UWP player) recommends Store install because "the store install ensures the app stays up to date automatically". It also lists network browsing and playback among its features. — [Screenbox README](https://cdn.jsdelivr.net/gh/huynhsontung/screenbox@main/README.md); [Store listing](https://apps.microsoft.com/detail/9ntsnmsvcb5l?hl=en-US)

### Inferences
- **Privacy policy:** a privacy policy URL is needed. A short page in the repo or on GitHub Pages saying that Marquee collects no personal data, sends no telemetry, keeps local logs only with `--log`, and only connects to URLs the user or Stremio hands it should be enough. Under §10.5.1 a Win32 app needs one regardless.
- **Auto-HDR is the clearest certification risk specific to this app.** Silently switching Windows HDR conflicts with §10.2.8 unless two things hold:
  1. It uses a supported, documented API. I believe the display-config advanced-colour API is documented Win32, but that comes from my own knowledge and is not sourced here; see Gaps. Whether reviewers treat it as a "supported method" for third-party apps is untested.
  2. The user consents, for example through a first-run or settings opt-in ("Turn on HDR automatically for HDR/DV content"), clearly disclosed and off or asked by default.

  The crash-safe restore helps with §10.2.7 (clean uninstall) and with user trust.
- **Stremio dependency:** the description should open with something like "Works with Stremio: Marquee plays streams that Stremio sends to it" to satisfy §10.2.4. The app must still be "fully functional" and testable (§10.1.2 / §10.3). Supporting local files and plain URLs, and putting test instructions with a self-hosted SDR test clip in the certification notes, lowers the risk of a "not testable" rejection.
- **IP and §11.8:** Marquee provides no content and no source discovery, which is consistent with the repo's torrent boundary. It is functionally a general player like VLC or Screenbox. The risk comes from **association**:
  - screenshots, the description or keywords naming Stremio add-ons or torrent sources;
  - a reviewer reading the app as a piracy front-end, since Microsoft defines content as including "anything... the product connects to";
  - IP-holder complaints through the infringement form.

  Keep metadata neutral ("plays HTTP(S) streams and local files, with Dolby Vision and Atmos"). Use only owned or Creative Commons footage in screenshots, and never mention add-ons. Stremio's reported removal from Google Play (secondary source, unverified) suggests that tying Marquee's identity closely to Stremio carries delisting risk, a risk Microsoft has not shown so far.
- **IARC:** a media player that plays arbitrary network content will probably get an "unrestricted internet" interactive-element notice. Under the old Microsoft rubric, anything enabling uncontrolled online access was at least 12+. §11.11.3 (opt-in for higher-rated web content) may be raised by a reviewer, but general-purpose players such as VLC do ship. This is uncertain.
- **Third-party codec Store packages:** prompting users to install Microsoft's own Store extensions (Dolby Vision Extensions, HEVC Video Extensions, or the Dolby DD+ decoder) is probably fine under §10.2.3, since they "enhance the functionality" and are acquired through the Store. §10.1.5's "other products published by you" clause does not literally cover Microsoft-published extensions. Disclosing the dependency in the description (§10.1.1 "important limitations") is the safe approach. Link to the Store product page (the Store deep-link URI scheme is from my own knowledge and is not sourced here) rather than bundling, because bundling would break §10.2.3 / §10.2.9 rules on bundled third-party software and could also raise codec licensing issues.
- **FFmpeg LGPL:** listing the Apache-2.0 licence plus the LGPL notices for FFmpeg in "Applicable license terms", or linking to them, and keeping the FFmpeg DLLs replaceable, is consistent with LGPL. Microsoft's Store terms are not known to conflict with LGPL shared-library use. This is an inference; I found no Microsoft statement on it.

### Gaps
- I found no published Microsoft Store rejection or delisting case specifically about a player tied to Stremio or a streaming add-on on Windows. Whether Stremio itself is on the Microsoft Store is unverified.
- Some third-party sites, not cited here, claim that Stremio was removed from Google Play and the Apple App Store in January 2026. I verified neither claim against a primary source.
- I did not source the documentation for the Windows API that switches HDR (advanced colour) programmatically, or for the Store deep-link URI scheme.
- I found no official guidance on whether switching the Windows HDR or advanced-colour state programmatically counts as a "supported method" under §10.2.8.
- I could not see the exact IARC questions for the app category, because the questionnaire is only visible inside Partner Center.
- I did not confirm the current prices of the HEVC or Dolby Vision extensions, or their Store product IDs.

---

## 5. SmartScreen: does Store distribution avoid it, and does it make the installer trusted outside the Store?

### Takeaway
Store installs never get SmartScreen warnings, for MSIX and for EXE/MSI (UAC may still show). A Store listing does **not** make the same installer trusted when it is downloaded from GitHub, because SmartScreen keys on the file hash and the publisher certificate, and since 2024 not even EV certificates bypass it.

### Cited Findings
- "**The simplest way to avoid SmartScreen warnings is to publish through the Microsoft Store.** Store-distributed apps are signed by a Microsoft certificate and are never subject to SmartScreen download warnings. The remainder of this article applies to apps distributed outside the Store." Store apps "are re-signed by Microsoft and carry full reputation". — [Microsoft Learn: SmartScreen reputation (updated 2026-08-17)](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)
- SmartScreen weighs "Publisher reputation" and "File hash reputation". Signed new files still warn "until its hash or publisher certificate accumulates sufficient evidence". Building reputation "can take several weeks and hundreds of clean installs". "There is no need (or mechanism) to manually submit a file for SmartScreen reputation review for consumer endpoints." — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)
- "EV certificates no longer bypass SmartScreen" (behaviour removed in 2024). — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation); [Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)
- The row for Store MSI/EXE reads "No SmartScreen prompts during Store install (UAC may still appear)". — [Microsoft Learn: Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)
- On Windows 11, "Smart App Control will block execution of unsigned files unless the file has a positive reputation," and its checks "apply to all executable files, not just those downloaded from the Internet." — [Microsoft Learn: SmartScreen reputation](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)
- A Microsoft Tech Community thread reports an app that is on the Store but still triggers SmartScreen when its installer is downloaded from the developer's site. This is anecdotal. — [Tech Community: SmartScreen false positives](https://techcommunity.microsoft.com/discussions/windows-security/smartscreen-false-positives/4497486)

### Inferences
- With MSIX via the Store, the Store-signed package exists only inside the Store, so it does nothing for a GitHub-distributed build. A separate GitHub download would still need its own signing (Artifact Signing, OV or SignPath) and would build SmartScreen reputation on its own.
- With the EXE route, the same signed installer is used for the Store and GitHub. The developer's certificate builds reputation through all downloads, but the Store listing itself does not grant trust to the GitHub copy.
- Smart App Control matters for an unsigned, unpackaged build. Unsigned FFmpeg DLLs or unsigned Marquee.exe could be blocked on clean Windows 11 installs where Smart App Control is on. Store MSIX avoids this because Microsoft signs the whole package.

### Gaps
- I found no Microsoft statement on whether Store-installed EXE apps' later self-updates, downloaded outside the Store, are SmartScreen-checked. They are normal downloads, so presumably yes if fetched via a browser-like path.

---

## 6. Real open-source examples: MSIX vs EXE route

### Takeaway
Files (MIT, WinUI 3) and Screenbox (GPL-3, UWP) ship MSIX through the Store and rely on its auto-updates, and Files also offers a separate sideload MSIX. OBS Studio uses the EXE route and its Store entry lags its releases, while Notepad++ has no official listing; with the EXE route, Store users get whatever installer URL was last submitted.

### Cited Findings
- **Files** (files-community, MIT):
  - It is distributed via the Microsoft Store, winget, and a sideload package with dependencies (VCLibs, Windows App Runtime) for x64 and ARM64.
  - Sideload self-update uses `packageManagement`, which "is removed from the Store build to avoid certification issues".
  - The Store and sideload builds are separate installs.
  - Sources: [Files docs: updates](https://files.community/docs/contributing/updates); [Files README](https://raw.githubusercontent.com/files-community/Files/main/.github/README.md)
- **Screenbox** (GPL-3.0, LibVLC/UWP player): the Store is the recommended install because it "stays up to date automatically". — [Screenbox README](https://cdn.jsdelivr.net/gh/huynhsontung/screenbox@main/README.md); [Microsoft Store listing](https://apps.microsoft.com/detail/9ntsnmsvcb5l?hl=en-US)
- **OBS Studio:**
  - The Store manifest shows an EXE installer, PackageVersion 32.0.1, publisher OBS Project.
  - A third-party guide says the Store entry lags and users should check for updates after installing.
  - The OBS forum reports Store install errors (0x8A150107) and lookalike or scam listings, so users must check the publisher name.
  - Sources: [Store manifest](https://storeedgefd.dsx.mp.microsoft.com/v9.0/packageManifests/XPFFH613W8V6LV?Market=PL); [third-party guide](https://obs-studio-app.github.io/install-obs-studio-windows.html); [OBS forum: unable to install via Store](https://obsproject.com/forum/threads/unable-to-install-obs-via-microsoft-store.186818/); [OBS forum: scam listing](https://obsproject.com/forum/threads/scam-theme-screen-recorder-studio-plus.143800/)
- **Notepad++:** a maintainer and the community say it "is not distributed through the Windows store". An unofficial Store build existed in 2018. — [Notepad++ community](https://community.notepad-plus-plus.org/topic/24071/notepad-store-version-for-windows-11); [Windows Central, 2018](https://www.windowscentral.com/notepad-windows-10-packed-full-coding-features)
- **VLC:** a BGR roundup says VLC "has made [its] way to the store". I found no source on which packaging route the current VLC listing uses. — [BGR](https://bgr.com/2086006/essential-apps-not-on-microsoft-store)
- **Kodi:** its Store or Xbox listing has been pulled and restored before (2017), and a 2021 UWP build was pulled for bugs. — [Windows Central](https://www.windowscentral.com/kodi-makes-its-xbox-one-return-following-store-removal); [Kodi forum](https://forum.kodi.tv/printthread.php?tid=363039)

### Inferences
- The closest model for Marquee is **Files**: WinUI 3, open source, a Store MSIX that the Store updates, plus a separately signed sideload MSIX on GitHub. The **OBS** model of an EXE listing that needs a self-updater shows the maintenance cost of the EXE route: each release means a new versioned URL plus re-certification, or the Store copy goes stale.
- Lookalike or scam listings of popular OSS apps are common, as OBS shows. Publishing an official listing early and linking it from the README helps users find the real app.

### Gaps
- I did not verify the packaging routes for PowerToys or VLC's current listing; the searches returned nothing usable.
- I found no first-hand developer write-up from 2025–2026 covering lessons from certification rejections for OSS media players specifically.

### Synthesis: route comparison for Marquee (inference built on the cited findings in all sections)

| | MSIX via Store | EXE/MSI via Store |
|---|---|---|
| Account | Free (Individual, ID + selfie) | Same |
| Signing | **Free; the Store re-signs** | **Developer pays.** All PE files must chain to a Trusted Root CA. Options: OV $150–300/yr, Artifact Signing ~$120/yr (individuals in US/CA only), or SignPath Foundation (free for qualifying OSS) |
| Hosting | Microsoft CDN | Developer (e.g. GitHub Releases, versioned and immutable URL) |
| Updates | Store and OS, every 24 h | The app's own updater, plus a new URL submission per release |
| Flights / private audience | Yes | No |
| WinAppSDK runtime | Store installs and services the framework | Bundled (self-contained) or installed by the installer |
| Engineering change | Package the app (single-project MSIX); check AppData virtualisation, file associations and the HDR-restore state | Build a silent offline installer (Inno/WiX), sign everything |
| SmartScreen | None for Store installs | None for Store installs; the GitHub copy builds reputation separately |
| Policy items either way | Privacy policy URL (§10.5.1), Stremio dependency disclosure (§10.2.4), auto-HDR consent (§10.2.8), IARC questionnaire (§11.11), neutral metadata (§11.2/§11.8) | Same, plus §10.2.9 / §10.4.4 |
