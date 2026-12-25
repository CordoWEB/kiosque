# Kiosque — lecteur de flux RSS pour Android

> *Toute l'actualité de vos sites, sans compte, sans pub, sans pistage.*

Kiosque est un lecteur de flux RSS / Atom pour **Android 13 (API 33) et versions ultérieures**, écrit en **C# / .NET MAUI 10**.
Vos abonnements et vos articles restent sur le téléphone, dans une base SQLite locale.

- **Télécharger** : [Kiosque sur Google Play](https://play.google.com/store/apps/details?id=net.cordoweb.kiosque)
- **Site** : [kiosque.cordoweb.net](https://kiosque.cordoweb.net)
- **Contact** : [formulaire du site](https://kiosque.cordoweb.net/contact.html)

Ce dépôt reçoit le code de chaque version publiée sur le Play Store. Le développement se fait en dehors de GitHub.

---

## Fonctionnalités

| Domaine | Ce que fait l'application |
|---|---|
| **Abonnements** | Ajout par l'adresse du flux **ou d'un simple site** (le flux est trouvé automatiquement via `<link rel="alternate">`, puis par les chemins courants `/feed`, `/rss.xml`…). Suggestions prêtes à l'emploi. Renommer et supprimer par le menu ⋮ ou par balayage. Un flux ouvert se supprime aussi depuis le menu ⋮ de la barre du haut. |
| **Partage Android** | Depuis Chrome ou une autre app : *Partager › S'abonner avec Kiosque*. |
| **Formats** | RSS 0.9x/2.0, RSS 1.0 (RDF), Atom 0.3/1.0, avec les extensions `content:encoded`, `dc:*` et `media:*`, plus les miniatures, enclosures et `itunes:image`. Analyse tolérante des flux mal formés (entités HTML, `&` isolés, encodages windows-1252/ISO-8859-x). |
| **Lecture** | Onglets *À la une* (tous les flux), *Flux*, *Favoris* et *Réglages*. Liste paginée avec vignettes, pastille « non lu » et recherche. Filtre « non lus uniquement » et action « tout marquer comme lu ». |
| **Dossiers** | Les flux se rangent dans des dossiers (menu ⋮ de l'onglet Flux). *À la une* propose alors un filtre par dossier ; toucher un dossier ouvre ses articles. |
| **Gestes** | Balayer vers la droite pour basculer lu / non lu, vers la gauche pour ajouter aux favoris. Tirer pour actualiser. |
| **Lecteur** | Mise en page soignée en mode clair ou sombre, avec une taille de texte réglable. Les liens s'ouvrent dans un onglet personnalisé du navigateur. Boutons *Précédent* / *Suivant* dans l'ordre de la liste d'origine. Boutons pour partager l'article, l'ouvrir sur le site d'origine ou le remarquer comme non lu. |
| **Arrière-plan** | Actualisation périodique via **JobScheduler** (de 15 min à 12 h, uniquement avec du réseau, conservée après un redémarrage). |
| **Notifications** | Résumé des nouveaux articles, avec la permission `POST_NOTIFICATIONS` d'Android 13 demandée au moment où vous l'activez. Réglable flux par flux ou pour tout un dossier (menu ⋮). |
| **Images hors ligne** | Option à trois niveaux : désactivées, vignettes seulement, ou vignettes et images des articles. Les images des articles non lus et des favoris sont téléchargées après chaque actualisation, en Wi-Fi uniquement si vous le souhaitez, et conservées quand vous ouvrez un article. Le cache a une taille maximale réglable : au-delà, les images les moins récemment affichées sont supprimées. Le lecteur sert les images depuis le cache, même sans réseau. |
| **Mises à jour** | Mises à jour intégrées de Google Play : le Play Store propose la nouvelle version, elle se télécharge en arrière-plan et l'utilisateur choisit quand redémarrer. Une version refusée n'est reproposée qu'après 7 jours. Recherche manuelle dans les réglages. |
| **Sobriété** | Requêtes HTTP conditionnelles (`ETag` / `If-Modified-Since`) : un flux inchangé ne télécharge rien. Compression gzip activée. |
| **Stockage** | Purge automatique des articles lus après 7, 30 ou 90 jours, ou jamais. Les favoris et les non-lus ne sont jamais supprimés, et un article purgé ne revient pas. |
| **OPML** | Import et export partageable, dossiers compris, pour migrer depuis ou vers Feedly, Inoreader, NetNewsWire… |
| **Apparence** | Mode système / clair / sombre et **8 palettes de couleurs** : Kiosque, Océan, Forêt, Lavande, Framboise, Lagon, Ambre et Ardoise. Le changement s'applique à chaud, lecteur compris. Le contraste de chaque palette est vérifié (WCAG AA). |
| **Sécurité** | JavaScript désactivé dans le lecteur. Le HTML est nettoyé : pas de scripts, de formulaires ni de gestionnaires `on*`, et les iframes sont remplacées par des liens. |

---

## Prérequis

- **Visual Studio 2026** avec la charge de travail **« Développement .NET Multiplateforme (.NET MAUI) »**.
- **SDK .NET 10**, installé avec VS.
- **SDK Android** : plateforme API 36, installée par VS ; la plateforme minimale ciblée est l'API 33.
- Un **émulateur Android 13 ou plus** (*Outils › Android › Gestionnaire d'appareils Android*) ou un téléphone en mode développeur.

## Démarrer

1. Ouvrez `Kiosque.slnx`.
2. Laissez VS restaurer les paquets NuGet.
3. Choisissez votre émulateur ou votre appareil dans la liste de débogage, puis **F5**.

Pour une version de publication : clic droit sur le projet › **Publier…**, avec votre propre clé de signature.

---

## Architecture

```
Kiosque/
├── MauiProgram.cs            Injection de dépendances, HttpClient, réglage de la WebView
├── App.xaml(.cs)             Thème, création de la fenêtre, planification au démarrage
├── AppShell.xaml(.cs)        4 onglets + routes (articles, article, addfeed), réception des partages
├── Models/                   Feed, Article (observable), ArticleTombstone, records et messages
├── Data/AppDatabase.cs       SQLite (sqlite-net) : WAL, index unique (FeedId, Guid), requêtes paginées
├── Services/
│   ├── FeedParser.cs         Analyse RSS/RDF/Atom + dates RFC 822/ISO 8601 + mode tolérant
│   ├── FeedService.cs        Découverte, ajout, actualisation parallèle (4 flux à la fois), purge
│   ├── HtmlUtil.cs           Texte brut, nettoyage HTML, 1re image, page HTML du lecteur
│   ├── OpmlService.cs        Import / export OPML
│   ├── ReadingList.cs        Ordre de lecture pour Précédent / Suivant
│   ├── ImageCacheService.cs  Images hors ligne
│   ├── ThemeService.cs       Palettes de couleurs, mode clair / sombre
│   ├── SettingsService.cs    Préférences
│   ├── DialogService.cs      Alertes, confirmations, saisie, toasts
│   └── PlatformServices.cs   Interfaces notification / planification + ShareInbox
├── ViewModels/               MVVM (CommunityToolkit.Mvvm) : Articles, Article, Feeds, AddFeed, Settings
├── Views/                    Pages XAML (bindings compilés via x:DataType)
├── Platforms/Android/        MainActivity (partage), JobService, notifications, manifeste
└── Resources/                Icône, splash, icônes SVG, styles clair / sombre
```

**Choix techniques**

- **MVVM avec CommunityToolkit.Mvvm** : `[ObservableProperty]`, `[RelayCommand]` et `WeakReferenceMessenger`, qui synchronise l'état lu / favori entre les onglets sans recharger les listes, et donc sans perdre la position de défilement.
- **Thèmes dynamiques** : `ThemeService` publie les ressources `Accent`, `OnAccent`, `NavBarBackground`, `ChipBackground` et `AccentBrush`, calculées selon la palette et le mode, puis recalculées quand le système bascule entre clair et sombre. Les vues les utilisent via `{DynamicResource …}`. Pour ajouter une palette, ajoutez une ligne dans `ThemeService.Palettes`.
- **Cache d'images** : `ImageCacheService` stocke un fichier par URL dans `CacheDirectory/images`. Sur Android, `CachingWebViewClient` intercepte les requêtes d'images du lecteur (`ShouldInterceptRequest`) pour les servir depuis le disque. Le nettoyage du HTML retire `srcset` et récupère les vraies adresses des images à chargement différé (`data-src`), pour que les adresses demandées correspondent à celles du cache.
- **sqlite-net-pcl** plutôt qu'EF Core : léger, rapide au démarrage, idéal sur mobile.
- **Analyseur maison (LINQ to XML)** plutôt que `System.ServiceModel.Syndication` : plus tolérant envers les flux réels, qui sont souvent imparfaits.
- **JobScheduler natif** plutôt que WorkManager : aucune dépendance AndroidX supplémentaire, donc aucun conflit de versions avec celles qu'embarque MAUI.
- Les pages et ViewModels sont résolus par l'injection de dépendances de Shell.
- API .NET 10 utilisées : `CreateWindow` (à la place de `MainPage`), `DisplayAlertAsync`, `CollectionView` et `Border` (à la place de `ListView` et `Frame`).
