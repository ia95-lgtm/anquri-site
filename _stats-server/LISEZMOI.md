# Statistiques du site ANQURI

Petit service .NET qui reçoit les événements envoyés par `analytics.js` et les affiche
dans un tableau de bord protégé par mot de passe. Il tourne à côté du lobby, sans y toucher.

- Adresse de collecte : `https://lobby.anquri.net/stats/event`
- Tableau de bord : `https://lobby.anquri.net/stats/`

Le dossier commence par `_` : GitHub Pages ne le publie pas avec le site.

## Ce qui est enregistré

Un fichier `events-AAAA-MM-JJ.jsonl` par jour, une ligne par événement : date, nom de
l'événement, page, propriétés (jeu, bouton, zone…), site de provenance, type d'appareil,
navigateur, système, langue.

Aucune adresse IP n'est écrite. Un visiteur est reconnu pendant une journée grâce à une
empreinte calculée avec un sel aléatoire, remplacé chaque jour : deux journées ne peuvent
pas être reliées. Les fichiers de plus de 400 jours sont supprimés automatiquement.

## Mise en service

Les commandes côté serveur supposent Linux avec systemd. À adapter si votre serveur est différent.

### 1. Compiler (sur ce PC)

```powershell
dotnet publish -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o publish
```

Remplacer `linux-x64` par `linux-arm64` si le serveur est en ARM (`uname -m` répond `aarch64`).
Le résultat est un seul fichier, `publish/anquri-stats`, qui n'a pas besoin de .NET sur le serveur.

### 2. Installer (sur le serveur)

```bash
sudo useradd --system --home /var/lib/anquri-stats --create-home anquri-stats
sudo mkdir -p /opt/anquri-stats
# copier publish/anquri-stats dans /opt/anquri-stats/ (scp, sftp…), puis :
sudo chmod +x /opt/anquri-stats/anquri-stats
sudo cp anquri-stats.service /etc/systemd/system/
```

Choisir le mot de passe du tableau de bord, long et aléatoire (`openssl rand -base64 32`),
et le placer dans un fichier lisible par root seulement :

```bash
sudo install -m 600 /dev/null /etc/anquri-stats.env
sudo nano /etc/anquri-stats.env        # une ligne : STATS_TOKEN=le-mot-de-passe
sudo systemctl daemon-reload
sudo systemctl enable --now anquri-stats
curl http://127.0.0.1:5080/health      # doit répondre « ok »
```

### 3. Exposer avec Caddy

Dans le bloc `lobby.anquri.net { … }` du Caddyfile, ajouter les lignes de `Caddyfile.extrait`,
puis `sudo systemctl reload caddy`.

### 4. Vérifier

1. Ouvrir `https://lobby.anquri.net/stats/` et entrer le mot de passe.
2. Publier le site, visiter `https://anquri.net/`, cliquer sur un bouton.
3. Actualiser le tableau de bord : la visite et le clic doivent y figurer.

Votre propre navigateur n'est pas compté s'il envoie « Do Not Track », ni si vous avez
cliqué sur « Do not count my visits » dans la page Privacy du site.

## Réglages (variables d'environnement)

| Variable | Rôle | Défaut |
|---|---|---|
| `STATS_TOKEN` | mot de passe du tableau de bord | aucun : tableau de bord fermé |
| `STATS_DATA` | dossier des fichiers | `./data` |
| `STATS_ORIGINS` | sites autorisés à envoyer | `https://anquri.net,https://www.anquri.net` |
| `STATS_RETENTION_DAYS` | durée de conservation | `400` |
| `ASPNETCORE_URLS` | adresse d'écoute | à fixer sur `http://127.0.0.1:5080` |

## Essayer en local

```powershell
$env:STATS_TOKEN='test'; $env:STATS_ORIGINS='http://localhost:8123'; $env:ASPNETCORE_URLS='http://127.0.0.1:5080'; dotnet run
```

Le tableau de bord est alors sur `http://127.0.0.1:5080/`. Pour que le site local y envoie
ses événements, mettre provisoirement dans `analytics.js` l'adresse
`http://127.0.0.1:5080/event` et ajouter `'localhost'` à `hosts`.

## Sauvegarde

Tout est dans `/var/lib/anquri-stats/data` : copier ce dossier suffit. Le bouton « Export »
du tableau de bord télécharge une journée.
