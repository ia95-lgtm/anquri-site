/* ANQURI — mesure d'audience (sans cookie, sans identifiant de visiteur).

   ── MISE EN SERVICE ─────────────────────────────────────────────────────────
   1. Choisir un service dans CONFIG.provider et renseigner son identifiant :
        'umami'        https://umami.is        → CONFIG.umami.websiteId
        'goatcounter'  https://goatcounter.com → CONFIG.goatcounter.code
        'endpoint'     votre propre serveur    → CONFIG.endpoint.url (reçoit du JSON en POST)
      Réglage actuel : 'endpoint', vers le service du dossier _stats-server (voir son LISEZMOI).
      Avec provider à '', rien n'est envoyé nulle part.
   2. Publier. Les pages vues sont comptées par le service ; ce fichier y ajoute
      les événements listés plus bas.

   ── VÉRIFIER SANS RIEN ENVOYER ──────────────────────────────────────────────
   Ouvrir n'importe quelle page avec ?stats=debug : chaque événement s'affiche
   dans la console du navigateur (reste actif pour l'onglet ; ?stats=off l'arrête).

   ── ÉVÉNEMENTS ──────────────────────────────────────────────────────────────
   steam_click     lien vers Steam (boutique ou forum)   game, label, zone
   demo_click      lien vers itch.io                     game, label, zone
   social_click    YouTube, TikTok                       network, zone
   email_click     lien mailto                           subject, zone
   download        fichier du kit presse                 file
   outbound        autre lien externe                    host, label, zone
   game_open       lien interne vers une page de jeu     game, zone
   nav_click       autre lien interne                    label, to, zone
   trailer_play    lecture d'une bande-annonce           video
   carousel_tab    onglet du carrousel « à la une »      game
   filter          filtre de la grille des jeux          value
   gallery_open    capture ouverte en plein écran        image
   sound_toggle    son de la vidéo d'accueil
   menu_open       menu mobile ou méga-menu              menu
   button_click    tout autre bouton                     label, zone
   scroll_depth    profondeur de lecture                 percent (25, 50, 75, 100)
   section_view    section affichée à l'écran            section
   not_found       page 404                              path, from
   Tous portent aussi « page » (chemin de la page).

   Pour nommer soi-même un clic : <a data-track="nom" data-track-label="libellé">.
   Depuis un autre script : window.anqTrack('nom', { cle: 'valeur' }).            */
(function () {
  'use strict';

  var CONFIG = {
    provider: 'endpoint',                           // 'umami' | 'goatcounter' | 'endpoint' | ''
    umami: { websiteId: '', src: 'https://cloud.umami.is/script.js' },
    goatcounter: { code: '' },                      // le « code » de https://CODE.goatcounter.com
    endpoint: { url: 'https://lobby.anquri.net/stats/event' },   // service du dossier _stats-server
    hosts: ['anquri.net', 'www.anquri.net'],        // rien n'est envoyé depuis un autre domaine (localhost, aperçus)
    respectDoNotTrack: true
  };

  var STEAM_APPS = { '5570430': 'totemyth', '5222030': 'heatsink' };
  var GAME_PAGES = ['totemyth', 'heatsink', 'survolt', 'saint-marc', 'ludus-master'];
  var OPT_OUT_KEY = 'anq-no-stats';

  /* ── état ────────────────────────────────────────────────────────────────── */
  function lit(store, k) { try { return window[store].getItem(k); } catch (e) { return null; } }
  function ecrit(store, k, v) { try { if (v === null) window[store].removeItem(k); else window[store].setItem(k, v); } catch (e) {} }

  var q = /[?&]stats=(debug|off)\b/.exec(location.search);
  if (q) ecrit('sessionStorage', 'anq-stats-debug', q[1] === 'debug' ? '1' : null);
  var debug = lit('sessionStorage', 'anq-stats-debug') === '1';

  var dnt = navigator.doNotTrack === '1' || window.doNotTrack === '1' || navigator.globalPrivacyControl === true;
  function refuse() { return lit('localStorage', OPT_OUT_KEY) === '1'; }
  function actif() {
    return !!CONFIG.provider && CONFIG.hosts.indexOf(location.hostname) !== -1 &&
      !(CONFIG.respectDoNotTrack && dnt) && !refuse();
  }

  var page = location.pathname.replace(/index\.html$/, '') || '/';
  var slug = (page.match(/([^\/]+?)(?:\.html)?$/) || [])[1] || '';
  var jeuCourant = GAME_PAGES.indexOf(slug) !== -1 ? slug : '';

  /* ── envoi ───────────────────────────────────────────────────────────────── */
  var file = [], pret = false;
  function envoie(nom, props) {
    var p = CONFIG.provider;
    if (p === 'umami') {
      if (window.umami && window.umami.track) window.umami.track(nom, props);
    } else if (p === 'goatcounter') {
      if (window.goatcounter && window.goatcounter.count) {
        // GoatCounter n'a pas de propriétés : l'essentiel passe dans le nom
        var d = props.game || props.network || props.label || props.value || props.section || props.percent || props.file || '';
        window.goatcounter.count({ path: nom + (d !== '' ? ' · ' + d : ''), title: props.zone || props.page, event: true });
      }
    } else if (p === 'endpoint' && CONFIG.endpoint.url) {
      var corps = JSON.stringify({ name: nom, props: props, ref: document.referrer || '', w: window.innerWidth, t: Date.now() });
      if (!(navigator.sendBeacon && navigator.sendBeacon(CONFIG.endpoint.url, new Blob([corps], { type: 'text/plain' })))) {
        try { fetch(CONFIG.endpoint.url, { method: 'POST', body: corps, keepalive: true, mode: 'no-cors' }); } catch (e) {}
      }
    }
  }
  function vide() { pret = true; file.splice(0).forEach(function (e) { envoie(e[0], e[1]); }); }

  function track(nom, props) {
    props = props || {};
    var net = { page: page };
    Object.keys(props).forEach(function (k) { if (props[k] !== '' && props[k] != null) net[k] = props[k]; });
    nom = String(nom).slice(0, 50);
    if (debug && window.console) console.log('%c[stats]%c ' + nom, 'color:#E8B45E;font-weight:bold', 'font-weight:bold', net);
    if (!actif()) return;
    if (pret) envoie(nom, net); else file.push([nom, net]);
  }
  window.anqTrack = track;

  /* ── chargement du service (compte aussi la page vue) ────────────────────── */
  function charge(src, attrs) {
    var s = document.createElement('script');
    s.async = true; s.src = src;
    Object.keys(attrs).forEach(function (k) { s.setAttribute(k, attrs[k]); });
    s.onload = vide;
    document.head.appendChild(s);
  }
  if (actif()) {
    if (CONFIG.provider === 'umami' && CONFIG.umami.websiteId) {
      charge(CONFIG.umami.src, { 'data-website-id': CONFIG.umami.websiteId, 'data-domains': CONFIG.hosts.join(',') });
    } else if (CONFIG.provider === 'goatcounter' && CONFIG.goatcounter.code) {
      charge('https://gc.zgo.at/count.js', { 'data-goatcounter': 'https://' + CONFIG.goatcounter.code + '.goatcounter.com/count' });
    } else if (CONFIG.provider === 'endpoint') {
      vide(); track('pageview', { title: document.title });
    }
  }
  if (debug && window.console) {
    console.log('%c[stats]%c pageview', 'color:#E8B45E;font-weight:bold', 'font-weight:bold',
      { page: page, envoi: actif() ? CONFIG.provider : 'aucun (' + (!CONFIG.provider ? 'service non configuré' : refuse() ? 'refus du visiteur' : dnt ? 'Do Not Track' : 'domaine hors liste') + ')' });
  }

  /* ── clics ───────────────────────────────────────────────────────────────── */
  function texte(el) {
    var titre = el.querySelector('h3,b');   // carte ou article entier dans un lien : son titre suffit
    var t = el.getAttribute('data-track-label') || el.getAttribute('aria-label') || (titre && titre.textContent) || el.textContent || '';
    t = t.replace(/\s+/g, ' ').trim();
    if (!t) { var i = el.querySelector('img[alt]'); if (i) t = i.alt; }
    return t.slice(0, 60);
  }
  function zone(el) {
    if (el.closest('.drawer')) return 'mobile-menu';
    if (el.closest('.mega')) return 'mega-menu';
    if (el.closest('header')) return 'header';
    if (el.closest('footer')) return 'footer';
    if (el.closest('.subnav')) return 'subnav';
    if (el.closest('.hero,.ghero')) return 'hero';
    if (el.closest('.feature')) return 'featured';
    var s = el.closest('section');
    if (s) return s.id || (s.getAttribute('aria-labelledby') || '').replace(/-t$/, '') || 'section';
    return 'page';
  }
  function fichier(chemin) { return (chemin.split('/').pop() || '').replace(/\.html$/, ''); }

  function decrit(el) {
    var z = zone(el), perso = el.getAttribute('data-track');
    if (perso) return [perso, { label: texte(el), zone: z }];

    if (el.tagName === 'A') {
      var href = el.getAttribute('href') || '', u;
      if (href.indexOf('mailto:') === 0) {
        var su = /[?&]subject=([^&]*)/.exec(href);
        return ['email_click', { subject: su ? decodeURIComponent(su[1]) : '', game: jeuCourant, zone: z }];
      }
      try { u = new URL(el.href); } catch (e) { return null; }
      if (el.hasAttribute('download')) return ['download', { file: fichier(u.pathname), zone: z }];
      if (u.host !== location.host) {
        var h = u.host.replace(/^www\./, '');
        if (/steampowered\.com$|steamcommunity\.com$/.test(h)) {
          var app = (/\/app\/(\d+)/.exec(u.pathname) || [])[1];
          return ['steam_click', { game: STEAM_APPS[app] || app || '', kind: /discussions/.test(u.pathname) ? 'forum' : /\/news\//.test(u.pathname) ? 'news' : 'store', label: texte(el), zone: z }];
        }
        if (/itch\.io$/.test(h)) return ['demo_click', { game: fichier(u.pathname) || jeuCourant, label: texte(el), zone: z }];
        if (/youtube\.com$|youtu\.be$/.test(h)) return ['social_click', { network: 'youtube', label: texte(el), zone: z }];
        if (/tiktok\.com$/.test(h)) return ['social_click', { network: 'tiktok', label: texte(el), zone: z }];
        return ['outbound', { host: h, label: texte(el), zone: z }];
      }
      var cible = fichier(u.pathname);
      if (GAME_PAGES.indexOf(cible) !== -1 && cible !== jeuCourant) return ['game_open', { game: cible, zone: z }];
      return ['nav_click', { label: texte(el), to: (cible || 'home') + u.hash, zone: z }];
    }

    // boutons
    if (el.classList.contains('yt')) return ['trailer_play', { video: el.getAttribute('data-yt'), game: jeuCourant || 'heatsink', zone: z }];
    if (el.classList.contains('tab')) return ['carousel_tab', { game: (el.getAttribute('aria-controls') || '').replace(/^slide-/, '') }];
    if (el.hasAttribute('data-f')) return ['filter', { value: el.getAttribute('data-f') }];
    if (el.hasAttribute('data-full')) return ['gallery_open', { image: fichier(el.getAttribute('data-full')).replace(/\.\w+$/, '') }];
    if (el.classList.contains('sound')) return ['sound_toggle', {}];
    if (el.classList.contains('burger')) return ['menu_open', { menu: 'mobile' }];
    if (el.closest('.has-mega')) return ['menu_open', { menu: 'games' }];
    if (el.hasAttribute('data-stats-optout') || el.closest('.lightbox')) return null;
    return ['button_click', { label: texte(el), zone: z }];
  }

  function clic(e) {
    if (e.type === 'auxclick' && e.button !== 1) return;
    var el = e.target.closest && e.target.closest('a,button');
    if (!el) return;
    var d = decrit(el);
    if (d) track(d[0], d[1]);
  }
  document.addEventListener('click', clic, true);
  document.addEventListener('auxclick', clic, true);   // clic molette = ouverture dans un nouvel onglet

  /* ── profondeur de lecture ───────────────────────────────────────────────── */
  var paliers = [25, 50, 75, 100], enAttente = false;
  function mesure() {
    enAttente = false;
    var total = document.documentElement.scrollHeight - window.innerHeight;
    if (total < 200) return;
    var pc = Math.min(100, Math.round((window.scrollY / total) * 100) + 1);
    while (paliers.length && pc >= paliers[0]) track('scroll_depth', { percent: paliers.shift() });
    if (!paliers.length) window.removeEventListener('scroll', surDefil);
  }
  function surDefil() { if (!enAttente) { enAttente = true; setTimeout(mesure, 400); } }
  window.addEventListener('scroll', surDefil, { passive: true });

  /* ── sections vues ───────────────────────────────────────────────────────── */
  function init() {
    if (document.body.getAttribute('data-page') === '404') track('not_found', { path: location.pathname, from: document.referrer });

    if ('IntersectionObserver' in window) {
      var io = new IntersectionObserver(function (es) {
        es.forEach(function (e) {
          if (e.isIntersecting) { track('section_view', { section: e.target.id }); io.unobserve(e.target); }
        });
      }, { rootMargin: '-45% 0px -45% 0px' });   // la section traverse le milieu de l'écran
      Array.prototype.forEach.call(document.querySelectorAll('main section[id]'), function (s) { io.observe(s); });
    }

    /* bouton « ne pas me compter » de la page Privacy */
    Array.prototype.forEach.call(document.querySelectorAll('[data-stats-optout]'), function (b) {
      var etat = document.querySelector('[data-stats-state]');
      function peint() {
        var non = refuse();
        b.textContent = non ? 'Count my visits again' : 'Do not count my visits';
        b.setAttribute('aria-pressed', non ? 'true' : 'false');
        if (etat) etat.textContent = non ? 'Your visits are not counted on this browser.'
          : dnt ? 'Your browser sends “Do Not Track”: your visits are not counted.'
          : 'Your visits are counted anonymously.';
      }
      b.addEventListener('click', function () { ecrit('localStorage', OPT_OUT_KEY, refuse() ? null : '1'); peint(); });
      peint();
    });
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init); else init();
})();
