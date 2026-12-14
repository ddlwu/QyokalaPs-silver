namespace Qyokala.Server.Protocol;

// Build 1.0.1.1 only. Recovered from the matching official executable:
// context RVA 0x6114330, decrypt RVA 0x6114030, row decoder RVA 0x6114570.
// Field mapping is the decoder jump table at RVA 0x6114914, checked against
// all 39 SDK row members and independently captured decoded rows.
public static class BattleDataBuild
{
    public const string ClientSha256 = "a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45";
    public const ulong MixMultiplier1 = 0xff51afd7ed558ccd, MixMultiplier2 = 0xc4ceb9fe1a85ec53;
    public const ulong RoleSalt = 0x9e3779b97f4a7c15, WorldSubtract = 0x40a7b892e31b1a47, AttributeSalt = 0x94d049bb133111eb;
    public const ulong ModeSalt = 0x3c79ac492ba7b653, KeySalt1 = 0xa24baed4963ee407, KeySalt2 = 0x9fb21c651e98df25;
    public const int MaxPayloadBytes = 65536;
    // Fields 1 and 19 are ignored by the native row decoder. Their meanings
    // are unknown; neither is invented or required for client row ingestion.
    public static IReadOnlyDictionary<int, string> Fields { get; } = new System.Collections.ObjectModel.ReadOnlyDictionary<int, string>(new Dictionary<int, string>
    {
        [2]="AttributeID", [3]="AttributeGrowthID", [4]="MAXHP", [5]="ATK", [6]="Def", [7]="DEF_ElementDamage_Res", [8]="DEF_Tenacity", [9]="MaxStun",
        [10]="ATK_Slash_Spec", [11]="ATK_Strike_Spec", [12]="ATK_Pierce_Spec", [13]="ATK_Fire_Spec", [14]="ATK_Ice_Spec", [15]="ATK_Thunder_Spec",
        [16]="ATK_Gravity_Spec", [17]="ATK_Radiation_Spec", [18]="ATK_Burst_Spec", [20]="DEF_BloodElement_Silver", [21]="DEF_BloodElement_BlackIron",
        [22]="DEF_BloodElement_Fire", [23]="DEF_BloodElement_Ice", [24]="DEF_BloodElement_Thunder", [25]="DEF_BloodElement_Gravity", [26]="DEF_BloodElement_Radiation",
        [27]="Stagger_Max", [28]="Stagger_RecoveryDelay", [29]="Stagger_RecoveryRate", [30]="Stagger_ProtectionTime", [31]="Counterattack_Max",
        [32]="Counterattack_RecoveryDelay", [33]="Counterattack_RecoveryRate", [34]="Counterattack_ProtectionTime", [35]="Counterattack_Multiplier",
        [36]="DEF_AbnElem_Threshold", [37]="ATK_PursueScale_Damage", [38]="DEF_PursueScale_Damage_Sub", [39]="ATK_Pursue_Damage", [40]="DEF_Pursue_Damage_Sub", [41]="Stagger_TriggerCount"
    });
}
