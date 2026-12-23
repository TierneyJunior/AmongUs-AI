namespace EHR.LightweightPeer;

/// <summary>
/// Own-only EHR RPC128 received values. RawSpeed is not PlayerPhysics.Speed or movement
/// permission; cooldown, role and death fields are observations, not native state authority.
/// Host Control association is structural and cannot authenticate the original sender.
/// </summary>
public sealed record OfflineOwnGeneralOptionsObservation(
    int RoleId, bool Dead, int DeathReason, float KillCooldown, float RawSpeed, long DeliveryOrdinal)
{
    public bool ObservationOnly => true;
    public bool PhysicsAuthorityAvailable => false;
}
