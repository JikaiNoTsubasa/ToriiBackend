# Objectif

On va modifier l'architecture du logiciel pour le rendre multi clients et configurable par les clients eux meme.

# Entités

Voici les entités:
 * Client: L'application contien une liste de client qui représente une entité légale. (ex: S2i Evolution: nous, Sportz: une société utilisant le logiciel et payant l'accès). Uniquement le super admin gère les Client
 * Customer: C'est l'entité actuelle Customer, ele représente des clients mais cette fois uniquement lié a un Client dédié. Un Client contient plusieurs Customer. Le Client peut les créer et les manager
 * Ticket: Comme aujourd'hui ça ne change pas, la communication avec les customer et les channel etc.
 * Project: Il ne sont plus liés au Customer, mais au Client. Le super admin manage les Client et active la gestion des projets par Client.

# General

L'architecture générale doit etre modulaire, pouvoir activer ou enlever des features aux Client (ex: Gestion des projets, gestion des tickets, et plus tard CMDB etc).
Le but est de préparer le socle du logiciel pour pouvoir faire de Torii un ERP complet, pour nous, mais aussi pour les Client.