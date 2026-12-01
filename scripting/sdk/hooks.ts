import type { GameSnapshot } from "./api/types";

export interface ChatPayload {
    /** "normal" | "shout" | "whisper" | "ping" */
    channel: string;
    senderId: number;
    text: string;
}

export interface PlayerPayload {
    uid: number;
    name: string;
}

export interface DamagePayload {
    /** Display name of whoever took the hit. */
    target: string;
    targetIsPlayer: boolean;
    /** Display name of the attacker; empty for environmental damage. */
    attacker: string;
    attackerIsPlayer: boolean;
    /** Damage applied by this hit (after resistances). */
    damage: number;
    targetHealth: number;
    targetMaxHealth: number;
    /** "Slash" | "Pierce" | "Blunt" | "Fire" | … */
    hitType: string;
}

export type ServerTickPayload = GameSnapshot;

/** An item stack that entered the local player's inventory from crafting or a grant. */
export interface ItemAddedPayload {
    /** Localized display name. */
    item: string;
    /** Prefab name of the dropped item, when known. */
    prefab: string | null;
    count: number;
    quality: number;
    /** Crafter/issuer identity as reported by the call; 0/"" when absent. */
    crafterId: number;
    crafterName: string;
}

/** A stack the local player picked up (manual or auto-pickup). */
export interface PlayerPickupPayload {
    item: string;
    prefab: string | null;
    count: number;
}

/** A world container the local player opened. Plugin-driven NPC panels are excluded. */
export interface ContainerOpenedPayload {
    /** Hover/display name of the container piece. */
    name: string;
    prefab: string;
    x: number;
    y: number;
    z: number;
}

/** A vanilla creature (mob/boss) died. Players use onPlayerDied. Relayed to the authority when the owner was a client; deduplicated by ZDO id. */
export interface CharacterDiedPayload {
    /** Stable ZDO id of the dead character — the occurrence key. */
    zdoId: string;
    /** Character display name. */
    name: string;
    /** Prefab name (Clone suffix stripped), e.g. "Boar", "Eikthyr". */
    prefab: string;
    isPlayer: boolean;
    isBoss: boolean;
    x: number;
    y: number;
    z: number;
}

/** A vanilla creature body became active (also on reactivation after body unload). */
export interface CharacterSpawnedPayload {
    name: string;
    prefab: string;
    isBoss: boolean;
    x: number;
    y: number;
    z: number;
}
