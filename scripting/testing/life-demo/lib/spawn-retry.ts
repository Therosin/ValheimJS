/** Limit scene-dependent spawn retries without stopping existing NPC simulation. */
export function canTrySpawn(state: Record<string, unknown>, now: number, hasPlayer: boolean): boolean {
    if (!hasPlayer) {
        state.spawnWaitingForPlayer = true;
        return false;
    }
    if (state.spawnWaitingForPlayer === true) {
        state.spawnWaitingForPlayer = false;
        state.spawnRetryAt = 0;
        state.spawnFailures = 0;
    }
    return now >= (typeof state.spawnRetryAt === "number" ? state.spawnRetryAt : 0);
}

export function spawnFailed(state: Record<string, unknown>, now: number): void {
    const failures = typeof state.spawnFailures === "number" ? state.spawnFailures : 0;
    state.spawnRetryAt = now + Math.min(60_000, 5_000 * 2 ** Math.min(failures, 4));
    state.spawnFailures = failures + 1;
}

export function spawnSucceeded(state: Record<string, unknown>): void {
    state.spawnRetryAt = 0;
    state.spawnFailures = 0;
}
