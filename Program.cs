using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Dishonored2Trainer
{
    static class Native
    {
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint PROCESS_VM_WRITE = 0x0020;
        public const uint PROCESS_VM_OPERATION = 0x0008;
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_RESERVE = 0x2000;
        public const uint MEM_RELEASE = 0x8000;
        public const uint MEM_FREE = 0x10000;
        public const uint PAGE_EXECUTE_READWRITE = 0x40;
        public const uint STILL_ACTIVE = 259;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_NOREPEAT = 0x4000;
        public const int WM_HOTKEY = 0x0312;

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORY_BASIC_INFORMATION
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public UIntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetExitCodeProcess(IntPtr hProc, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr hProc, IntPtr addr, byte[] buf, int size, out IntPtr read);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteProcessMemory(IntPtr hProc, IntPtr addr, byte[] buf, int size, out IntPtr written);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualProtectEx(IntPtr hProc, IntPtr addr, UIntPtr size, uint newProt, out uint oldProt);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAllocEx(IntPtr hProc, IntPtr addr, UIntPtr size, uint allocType, uint prot);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFreeEx(IntPtr hProc, IntPtr addr, UIntPtr size, uint freeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern UIntPtr VirtualQueryEx(IntPtr hProc, IntPtr addr, out MEMORY_BASIC_INFORMATION mbi, UIntPtr len);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FlushInstructionCache(IntPtr hProc, IntPtr addr, UIntPtr size);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mod, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    }

    sealed class BytePatch
    {
        public readonly string Name;
        public readonly uint Rva;
        public readonly byte[] Expected;
        public readonly byte[] Patched;

        public BytePatch(string name, uint rva, byte[] expected, byte[] patched)
        {
            if (expected.Length != patched.Length) throw new ArgumentException("Patch length mismatch");
            Name = name; Rva = rva; Expected = expected; Patched = patched;
        }
    }

    sealed class CVarInt
    {
        public readonly string Name;
        public readonly uint ValueRva; // idCVar base RVA + 0x28 (integerValue)
        public readonly int DefaultVal;
        public readonly int ActiveVal;

        public CVarInt(string name, uint baseRva, int defaultVal, int activeVal)
        {
            Name = name; ValueRva = baseRva + 0x28u; DefaultVal = defaultVal; ActiveVal = activeVal;
        }
    }

    // Verified statically against Steam Dishonored2.exe buildid 17576867 (PE Time 2025-02-06, size 41,134,632)
    static class Offsets
    {
        public const uint TextStartRva = 0x00001000;
        public const uint RdataStartRva = 0x01A7E000;
        public const uint DataStartRva = 0x02272000;
        public const uint GameLocalPtrRva = 0x039A5290;
        public const int LocalPlayerOffset = 0x003130B0;

        public const uint InventoryVtableRva = 0x01B9A878;    // arkCpntInventory
        public const uint PowerSystemVtableRva = 0x01B550E8;  // arkCpntPlayerPowerSystem ([[cpnt+8]+0x498] = m_runeDecl)
        public const uint CraftingVtableRva = 0x01B50368;     // arkCpntBoneCharmCrafting ([[cpnt+8]+0xC0]  = m_runeDecl)
        public const uint ThrowableVtableRva = 0x01B9D8B8;    // arkCpntWeaponThrowable
        public const uint PlaceableVtableRva = 0x01B54538;    // arkCpntWeaponPlaceable
        public const uint ConsumeMagFuncRva = 0x00639360;

        // Live engine CVars (all verified with active .text reads)
        public static readonly CVarInt ManaEnable = new CVarInt("gp_manaEnable", 0x0398DBB0, 1, 0);
        public static readonly CVarInt PowerCooldown = new CVarInt("gp_powerCooldownEnable", 0x03987CD0, 1, 0);
        public static readonly CVarInt InstantBlink = new CVarInt("player_debug_instantBlink", 0x03995070, 0, 1);
        public static readonly CVarInt AdrenalineForever = new CVarInt("ark_adrenalineFullForever", 0x0397FFF0, 0, 1);
        public static readonly CVarInt BendTimeForever = new CVarInt("ark_bendTimeLastsForever", 0x03987D80, 0, 1);
        public static readonly CVarInt StopTime = new CVarInt("g_stopTime", 0x039A0E10, 0, 1);
        public static readonly CVarInt AllowAutoCvarReset = new CVarInt("g_allowAutoCvarReset", 0x039A5EE0, 1, 0);
        public static readonly CVarInt[] AllCVars = new CVarInt[]
        {
            ManaEnable, PowerCooldown, InstantBlink, AdrenalineForever, BendTimeForever, StopTime, AllowAutoCvarReset
        };

        // Surgical in-place patches
        public static readonly BytePatch Oxygen = new BytePatch(
            "Unlimited Oxygen (arkCpntPlayerBreath::ConsumeBreath)",
            0x004C07D4,
            new byte[] { 0xF3, 0x0F, 0x5C, 0xC1 }, // subss xmm0, xmm1
            new byte[] { 0x90, 0x90, 0x90, 0x90 });

        public static readonly BytePatch PlayerVisionIgnore = new BytePatch(
            "Invisibility Ignore Spotted Player (arkCpntAISensor_Vision::HandlePlayerSpotted)",
            0x005F0860,
            new byte[] { 0x48, 0x8B, 0xC4 }, // mov rax, rsp
            new byte[] { 0xC3, 0x90, 0x90 }); // ret; nop; nop

        public static readonly BytePatch AttentionGainBlock = new BytePatch(
            "Invisibility Block All Awareness Gain (arkCpntAIReasoner_Attention::ApplyAttentionGain)",
            0x005E87D0,
            new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08 }, // mov [rsp+8], rbx
            new byte[] { 0x31, 0xC0, 0xC3, 0x90, 0x90 }); // xor eax, eax; ret; nop; nop

        public static readonly BytePatch[] Invisibility = new BytePatch[] { PlayerVisionIgnore, AttentionGainBlock };

        public static readonly BytePatch HealthPotions = new BytePatch(
            "Unlimited Health Potions (ConsumeHealthPotion)",
            0x00719507,
            new byte[] { 0xE8, 0xE4, 0xB2, 0xEF, 0xFF }, // call RemoveItemByIndex
            new byte[] { 0xB8, 0x01, 0x00, 0x00, 0x00 }); // mov eax, 1

        public static readonly BytePatch ManaPotions = new BytePatch(
            "Unlimited Mana Potions (ConsumeManaPotion)",
            0x00745B7E,
            new byte[] { 0xE8, 0x6D, 0xEC, 0xEC, 0xFF }, // call RemoveItemByIndex
            new byte[] { 0xB8, 0x01, 0x00, 0x00, 0x00 }); // mov eax, 1

        // Code-cave hook sites
        public const uint DamageHookRva = 0x007192A0;
        public static readonly byte[] DamageHookOrig = new byte[] { 0x48, 0x3B, 0xC3, 0x0F, 0x85, 0xBB, 0x00, 0x00, 0x00 };
        public static readonly byte[] DamageAfterHookSig = new byte[] { 0x0F, 0xB6, 0x45, 0x10, 0xC0, 0xE8, 0x02, 0xA8, 0x01 };
        public const uint DamagePlayerRetRva = 0x007192A9;
        public const uint DamageNpcRetRva = 0x00719364;

        public const uint GetCoinsHookRva = 0x00614D40;
        public static readonly byte[] GetCoinsHookOrig = new byte[] { 0x8B, 0x81, 0x6C, 0x01, 0x00, 0x00, 0x2B, 0x81, 0x70, 0x01, 0x00, 0x00, 0xC3 };

        public const uint ItemRemoveHookRva = 0x0063C800;
        public static readonly byte[] ItemRemoveHookOrig = new byte[] { 0x48, 0x8B, 0xC1, 0x8B, 0x49, 0x20 };
        public const uint ItemRemoveRetRva = 0x0063C806;

        public const uint AmmoHookRva = 0x00639375;
        public static readonly byte[] AmmoHookOrig = new byte[] { 0x48, 0x8B, 0xD9, 0x33, 0xC9, 0x8D, 0x47, 0xFF };
        public const uint AmmoNormalRetRva = 0x0063937D;
        public const uint AmmoSkipRemoveRetRva = 0x006393C0;

        // Cave layout offsets
        public const int CaveGodFlag = 0x000;
        public const int CaveOhkFlag = 0x004;
        public const int CaveOhkDamageFloat = 0x008;
        public const int CavePlayerInvPtr = 0x010;
        public const int CaveGameLocalPtrAddr = 0x018;
        public const int CaveUnlimitedItemsFlag = 0x020;
        public const int CaveNoReloadFlag = 0x024;
        public const int CaveUnlimitedAmmoFlag = 0x028;
        public const int CaveThrowableVtable = 0x030;
        public const int CavePlaceableVtable = 0x038;
        public const int CaveDamageCode = 0x040;
        public const int CaveGetCoinsCode = 0x100;
        public const int CaveItemRemoveCode = 0x140;
        public const int CaveAmmoCode = 0x180;

        public static IEnumerable<Tuple<string, uint, byte[]>> AllVerifyTargets()
        {
            yield return Tuple.Create(Oxygen.Name, Oxygen.Rva, Oxygen.Expected);
            yield return Tuple.Create(PlayerVisionIgnore.Name, PlayerVisionIgnore.Rva, PlayerVisionIgnore.Expected);
            yield return Tuple.Create(AttentionGainBlock.Name, AttentionGainBlock.Rva, AttentionGainBlock.Expected);
            yield return Tuple.Create(HealthPotions.Name, HealthPotions.Rva, HealthPotions.Expected);
            yield return Tuple.Create(ManaPotions.Name, ManaPotions.Rva, ManaPotions.Expected);
            yield return Tuple.Create("Damage Hook (Health + OHK)", DamageHookRva, DamageHookOrig);
            yield return Tuple.Create("Damage Post-Hook Self-Heal Sig", DamagePlayerRetRva, DamageAfterHookSig);
            yield return Tuple.Create("GetCoins Hook (Inventory Ptr)", GetCoinsHookRva, GetCoinsHookOrig);
            yield return Tuple.Create("ItemRemove Hook (Unlimited Runes/Items)", ItemRemoveHookRva, ItemRemoveHookOrig);
            yield return Tuple.Create("Ammo/Throwables Hook (ConsumeMagazineAmmo)", AmmoHookRva, AmmoHookOrig);
        }
    }

    sealed class GameTrainer : IDisposable
    {
        private IntPtr _hProc = IntPtr.Zero;
        private int _pid;
        private long _baseAddr;
        private long _caveAddr;
        private bool _hooksInstalled;

        public bool IsAttached { get { return _hProc != IntPtr.Zero; } }
        public string StatusText { get; private set; }

        public GameTrainer() { StatusText = "等待启动 Dishonored2.exe ..."; }

        public bool TryAttach()
        {
            if (IsAttached)
            {
                uint exitCode;
                if (Native.GetExitCodeProcess(_hProc, out exitCode) && exitCode == Native.STILL_ACTIVE)
                    return true;
                Detach(false);
            }

            var procs = Process.GetProcessesByName("Dishonored2");
            if (procs.Length == 0)
            {
                StatusText = "未检测到 Dishonored2.exe（请先通过 Steam 启动游戏）";
                return false;
            }

            IntPtr h = IntPtr.Zero;
            try
            {
                var proc = procs[0];
                h = Native.OpenProcess(
                    Native.PROCESS_VM_READ | Native.PROCESS_VM_WRITE | Native.PROCESS_VM_OPERATION | Native.PROCESS_QUERY_INFORMATION,
                    false, proc.Id);
                if (h == IntPtr.Zero)
                {
                    StatusText = "无法打开进程（请尝试以管理员身份运行本修改器）";
                    return false;
                }

                long baseAddr = proc.MainModule.BaseAddress.ToInt64();
                // Verify target executable matches expected buildid 17576867 (or self-heal if previous trainer crashed)
                byte[] check = ReadBytes(h, baseAddr + Offsets.DamageHookRva, Offsets.DamageHookOrig.Length);
                bool needSelfHeal = false;
                if (!BytesEqual(check, Offsets.DamageHookOrig))
                {
                    byte[] postSig = ReadBytes(h, baseAddr + Offsets.DamagePlayerRetRva, Offsets.DamageAfterHookSig.Length);
                    bool wasOurHook = check != null && check[0] == 0xE9
                        && check[5] == 0x90 && check[6] == 0x90 && check[7] == 0x90 && check[8] == 0x90
                        && BytesEqual(postSig, Offsets.DamageAfterHookSig);
                    if (!wasOurHook)
                    {
                        Native.CloseHandle(h);
                        h = IntPtr.Zero;
                        StatusText = "检测到 Dishonored2.exe，但版本特征码不匹配（仅支持 Steam buildid 17576867）";
                        return false;
                    }
                    needSelfHeal = true;
                }

                _hProc = h;
                h = IntPtr.Zero;
                _pid = proc.Id;
                _baseAddr = baseAddr;
                if (needSelfHeal)
                {
                    WriteCodeBytes(_baseAddr + Offsets.DamageHookRva, Offsets.DamageHookOrig);
                    WriteCodeBytes(_baseAddr + Offsets.GetCoinsHookRva, Offsets.GetCoinsHookOrig);
                    WriteCodeBytes(_baseAddr + Offsets.ItemRemoveHookRva, Offsets.ItemRemoveHookOrig);
                    WriteCodeBytes(_baseAddr + Offsets.AmmoHookRva, Offsets.AmmoHookOrig);
                    System.Threading.Thread.Sleep(50);
                    ResetPatchesAndCVars();
                }
                if (!InstallCodeCaveAndHooks())
                {
                    Detach(true);
                    StatusText = "附加成功但分配代码区或安装钩子失败";
                    return false;
                }
                StatusText = string.Format("已挂载 Dishonored2.exe (PID {0}) - 版本校验通过", _pid);
                return true;
            }
            catch (Exception ex)
            {
                if (h != IntPtr.Zero) Native.CloseHandle(h);
                StatusText = "挂载异常: " + ex.Message;
                return false;
            }
            finally
            {
                foreach (var p in procs) p.Dispose();
            }
        }

        public static byte[] BuildCodeCave(long caveAddr, long baseAddr)
        {
            byte[] cave = new byte[0x240];
            Buffer.BlockCopy(BitConverter.GetBytes(999999.0f), 0, cave, Offsets.CaveOhkDamageFloat, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(baseAddr + Offsets.GameLocalPtrRva), 0, cave, Offsets.CaveGameLocalPtrAddr, 8);
            Buffer.BlockCopy(BitConverter.GetBytes(baseAddr + Offsets.ThrowableVtableRva), 0, cave, Offsets.CaveThrowableVtable, 8);
            Buffer.BlockCopy(BitConverter.GetBytes(baseAddr + Offsets.PlaceableVtableRva), 0, cave, Offsets.CavePlaceableVtable, 8);

            // 1) Damage hook at +0x040 (God Mode + One-Hit Kill via rax==rbx LocalPlayer check)
            int o = Offsets.CaveDamageCode;
            WriteSeq(cave, ref o, 0x48, 0x3B, 0xC3); // cmp rax, rbx
            int jneNpcPos = o + 1;
            WriteSeq(cave, ref o, 0x75, 0x00);       // jne npcBranch
            WriteCmpRipZero(cave, ref o, Offsets.CaveGodFlag);
            WriteSeq(cave, ref o, 0x74, 0x04, 0x45, 0x0F, 0x57, 0xDB); // je +4; xorps xmm11, xmm11
            WriteJmp(cave, ref o, caveAddr + o, baseAddr + Offsets.DamagePlayerRetRva);

            cave[jneNpcPos] = (byte)(o - (jneNpcPos + 1));
            WriteCmpRipZero(cave, ref o, Offsets.CaveOhkFlag);
            int jeSkipPos = o + 1;
            WriteSeq(cave, ref o, 0x74, 0x00);       // je skipOhk
            WriteSeq(cave, ref o, 0x45, 0x0F, 0x2E, 0xDA); // ucomiss xmm11, xmm10
            int jbeSkipPos = o + 1;
            WriteSeq(cave, ref o, 0x76, 0x00);       // jbe skipOhk (skip <=0 or NaN damage)
            WriteSeq(cave, ref o, 0xF3, 0x44, 0x0F, 0x10, 0x1D); // movss xmm11, [rip+disp]
            WriteRipDisp(cave, ref o, Offsets.CaveOhkDamageFloat, 0);
            cave[jeSkipPos] = (byte)(o - (jeSkipPos + 1));
            cave[jbeSkipPos] = (byte)(o - (jbeSkipPos + 1));
            WriteJmp(cave, ref o, caveAddr + o, baseAddr + Offsets.DamageNpcRetRva);

            // 2) GetCoins hook at +0x100 (captures playerInventory* in rcx -> +0x010)
            o = Offsets.CaveGetCoinsCode;
            WriteSeq(cave, ref o, 0x48, 0x89, 0x0D); // mov [rip+disp], rcx
            WriteRipDisp(cave, ref o, Offsets.CavePlayerInvPtr, 0);
            WriteSeq(cave, ref o, 0x8B, 0x81, 0x6C, 0x01, 0x00, 0x00, 0x2B, 0x81, 0x70, 0x01, 0x00, 0x00, 0xC3);

            // 3) ItemRemove hook at +0x140 (sole caller 0x0061483F has rsi = arkCpntInventory*; LocalPlayer-only)
            o = Offsets.CaveItemRemoveCode;
            WriteCmpRipZero(cave, ref o, Offsets.CaveUnlimitedItemsFlag);
            int irJeOrig1 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // je orig
            WriteSeq(cave, ref o, 0x48, 0x85, 0xF6);                   // test rsi, rsi
            int irJzOrig2 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // jz orig
            WriteSeq(cave, ref o, 0x48, 0x8B, 0x05);                   // mov rax, [rip+CaveGameLocalPtrAddr]
            WriteRipDisp(cave, ref o, Offsets.CaveGameLocalPtrAddr, 0);
            WriteSeq(cave, ref o, 0x48, 0x8B, 0x00);                   // mov rax, [rax]
            WriteSeq(cave, ref o, 0x48, 0x85, 0xC0);                   // test rax, rax
            int irJzOrig3 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // jz orig
            WriteSeq(cave, ref o, 0x48, 0x8B, 0x80);                   // mov rax, [rax+0x3130B0]
            Buffer.BlockCopy(BitConverter.GetBytes(Offsets.LocalPlayerOffset), 0, cave, o, 4); o += 4;
            WriteSeq(cave, ref o, 0x48, 0x39, 0x46, 0x10);             // cmp [rsi+0x10], rax
            int irJneOrig4 = o + 1; WriteSeq(cave, ref o, 0x75, 0x00); // jne orig
            WriteSeq(cave, ref o, 0x8B, 0xC2, 0xC3);                   // mov eax, edx; ret
            cave[irJeOrig1] = (byte)(o - (irJeOrig1 + 1));
            cave[irJzOrig2] = (byte)(o - (irJzOrig2 + 1));
            cave[irJzOrig3] = (byte)(o - (irJzOrig3 + 1));
            cave[irJneOrig4] = (byte)(o - (irJneOrig4 + 1));
            WriteSeq(cave, ref o, 0x48, 0x8B, 0xC1, 0x8B, 0x49, 0x20);
            WriteJmp(cave, ref o, caveAddr + o, baseAddr + Offsets.ItemRemoveRetRva);

            // 4) ConsumeMagazineAmmo hook at +0x180 (keeps clip & inventory in sync; prevents single-grenade/mine holster)
            o = Offsets.CaveAmmoCode;
            WriteSeq(cave, ref o, 0x48, 0x8B, 0xD9, 0x33, 0xC9);       // mov rbx, rcx; xor ecx, ecx
            WriteSeq(cave, ref o, 0x48, 0x8B, 0x43, 0x68);             // mov rax, [rbx+0x68] (weapon->m_inventory)
            WriteSeq(cave, ref o, 0x48, 0x85, 0xC0);                   // test rax, rax
            int amJzNorm1 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // jz normalFire
            WriteSeq(cave, ref o, 0x48, 0x8B, 0x15);                   // mov rdx, [rip+CaveGameLocalPtrAddr]
            WriteRipDisp(cave, ref o, Offsets.CaveGameLocalPtrAddr, 0);
            WriteSeq(cave, ref o, 0x48, 0x8B, 0x12);                   // mov rdx, [rdx]
            WriteSeq(cave, ref o, 0x48, 0x85, 0xD2);                   // test rdx, rdx
            int amJzNorm2 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // jz normalFire
            WriteSeq(cave, ref o, 0x48, 0x8B, 0x92);                   // mov rdx, [rdx+0x3130B0]
            Buffer.BlockCopy(BitConverter.GetBytes(Offsets.LocalPlayerOffset), 0, cave, o, 4); o += 4;
            WriteSeq(cave, ref o, 0x48, 0x39, 0x50, 0x10);             // cmp [rax+0x10], rdx
            int amJneNorm3 = o + 1; WriteSeq(cave, ref o, 0x75, 0x00); // jne normalFire

            WriteCmpRipZero(cave, ref o, Offsets.CaveNoReloadFlag);
            int amJneSkip1 = o + 1; WriteSeq(cave, ref o, 0x75, 0x00); // jne skipRemove

            WriteCmpRipZero(cave, ref o, Offsets.CaveUnlimitedAmmoFlag);
            int amJeNorm4 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // je normalFire

            WriteSeq(cave, ref o, 0x48, 0x8B, 0x03);                   // mov rax, [rbx] (weapon vtable)
            WriteSeq(cave, ref o, 0x48, 0x3B, 0x05);                   // cmp rax, [rip+CaveThrowableVtable]
            WriteRipDisp(cave, ref o, Offsets.CaveThrowableVtable, 0);
            int amJeSkip2 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // je skipRemove
            WriteSeq(cave, ref o, 0x48, 0x3B, 0x05);                   // cmp rax, [rip+CavePlaceableVtable]
            WriteRipDisp(cave, ref o, Offsets.CavePlaceableVtable, 0);
            int amJeSkip3 = o + 1; WriteSeq(cave, ref o, 0x74, 0x00);  // je skipRemove

            // Gun/Crossbow with UnlimitedAmmo ON & NoReload OFF: decrement clip, skip inventory removal
            WriteSeq(cave, ref o, 0x8D, 0x47, 0xFF);                   // lea eax, [rdi-1]
            WriteSeq(cave, ref o, 0x85, 0xC0, 0x0F, 0x48, 0xC1);       // test eax, eax; cmovs eax, ecx
            WriteSeq(cave, ref o, 0x89, 0x83, 0xA0, 0x00, 0x00, 0x00); // mov [rbx+0xA0], eax

            // skipRemove:
            cave[amJneSkip1] = (byte)(o - (amJneSkip1 + 1));
            cave[amJeSkip2] = (byte)(o - (amJeSkip2 + 1));
            cave[amJeSkip3] = (byte)(o - (amJeSkip3 + 1));
            WriteJmp(cave, ref o, caveAddr + o, baseAddr + Offsets.AmmoSkipRemoveRetRva);

            // normalFire:
            cave[amJzNorm1] = (byte)(o - (amJzNorm1 + 1));
            cave[amJzNorm2] = (byte)(o - (amJzNorm2 + 1));
            cave[amJneNorm3] = (byte)(o - (amJneNorm3 + 1));
            cave[amJeNorm4] = (byte)(o - (amJeNorm4 + 1));
            WriteSeq(cave, ref o, 0x8D, 0x47, 0xFF);                   // lea eax, [rdi-1]
            WriteJmp(cave, ref o, caveAddr + o, baseAddr + Offsets.AmmoNormalRetRva);

            return cave;
        }

        private bool InstallCodeCaveAndHooks()
        {
            _caveAddr = AllocNear(_baseAddr, 0x1000);
            if (_caveAddr == 0) return false;

            byte[] cave = BuildCodeCave(_caveAddr, _baseAddr);
            if (!WriteBytesRaw(_caveAddr, cave)) return false;

            // Install jumps at the 4 hook sites (rollback cleanly on partial failure)
            bool h1 = WriteJmpPatch(Offsets.DamageHookRva, Offsets.DamageHookOrig, _caveAddr + Offsets.CaveDamageCode);
            bool h2 = h1 && WriteJmpPatch(Offsets.GetCoinsHookRva, Offsets.GetCoinsHookOrig, _caveAddr + Offsets.CaveGetCoinsCode);
            bool h3 = h2 && WriteJmpPatch(Offsets.ItemRemoveHookRva, Offsets.ItemRemoveHookOrig, _caveAddr + Offsets.CaveItemRemoveCode);
            bool h4 = h3 && WriteJmpPatch(Offsets.AmmoHookRva, Offsets.AmmoHookOrig, _caveAddr + Offsets.CaveAmmoCode);
            if (!h4)
            {
                if (h3) WriteCodeBytes(_baseAddr + Offsets.ItemRemoveHookRva, Offsets.ItemRemoveHookOrig);
                if (h2) WriteCodeBytes(_baseAddr + Offsets.GetCoinsHookRva, Offsets.GetCoinsHookOrig);
                if (h1) WriteCodeBytes(_baseAddr + Offsets.DamageHookRva, Offsets.DamageHookOrig);
                return false;
            }

            _hooksInstalled = true;
            return true;
        }

        private bool WriteJmpPatch(uint rva, byte[] orig, long targetAddr)
        {
            long src = _baseAddr + rva;
            long rel = targetAddr - (src + 5);
            if (rel < int.MinValue || rel > int.MaxValue) return false;
            byte[] patch = new byte[orig.Length];
            patch[0] = 0xE9;
            Buffer.BlockCopy(BitConverter.GetBytes((int)rel), 0, patch, 1, 4);
            for (int i = 5; i < patch.Length; i++) patch[i] = 0x90;
            return WriteCodeBytes(src, patch);
        }

        private static void WriteSeq(byte[] buf, ref int off, params byte[] seq)
        {
            Buffer.BlockCopy(seq, 0, buf, off, seq.Length);
            off += seq.Length;
        }

        private static void WriteRipDisp(byte[] buf, ref int off, int targetOffset, int trailingImmBytes)
        {
            int disp = targetOffset - (off + 4 + trailingImmBytes);
            Buffer.BlockCopy(BitConverter.GetBytes(disp), 0, buf, off, 4);
            off += 4;
        }

        private static void WriteCmpRipZero(byte[] buf, ref int off, int targetOffset)
        {
            WriteSeq(buf, ref off, 0x83, 0x3D);
            WriteRipDisp(buf, ref off, targetOffset, 1);
            buf[off++] = 0x00;
        }

        private static void WriteJmp(byte[] buf, ref int off, long fromAddr, long toAddr)
        {
            long rel = toAddr - (fromAddr + 5);
            if (rel < int.MinValue || rel > int.MaxValue) throw new OverflowException("Code cave out of rel32 range");
            buf[off++] = 0xE9;
            Buffer.BlockCopy(BitConverter.GetBytes((int)rel), 0, buf, off, 4);
            off += 4;
        }

        private long AllocNear(long baseAddr, int size)
        {
            uint mbiSize = (uint)Marshal.SizeOf(typeof(Native.MEMORY_BASIC_INFORMATION));
            // 1) Fast forward region walk above module image
            long maxAddr = baseAddr + 0x70000000L;
            for (long addr = (baseAddr + 0x04000000L) & ~0xFFFFL; addr < maxAddr; )
            {
                Native.MEMORY_BASIC_INFORMATION mbi;
                if (Native.VirtualQueryEx(_hProc, new IntPtr(addr), out mbi, new UIntPtr(mbiSize)) == UIntPtr.Zero)
                    break;
                long regBase = mbi.BaseAddress.ToInt64();
                long regEnd = regBase + (long)mbi.RegionSize.ToUInt64();
                if (mbi.State == Native.MEM_FREE)
                {
                    long cand = (Math.Max(addr, regBase) + 0xFFFFL) & ~0xFFFFL;
                    if (cand + size <= regEnd && cand - baseAddr < 0x70000000L)
                    {
                        IntPtr p = Native.VirtualAllocEx(_hProc, new IntPtr(cand), new UIntPtr((uint)size),
                            Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
                        if (p != IntPtr.Zero) return p.ToInt64();
                    }
                }
                long next = (regEnd + 0xFFFFL) & ~0xFFFFL;
                addr = next > addr ? next : addr + 0x10000L;
            }

            // 2) Fallback downward region walk right below module base
            long minAddr = Math.Max(0x100000L, baseAddr - 0x70000000L);
            for (long addr = (baseAddr - 0x10000L) & ~0xFFFFL; addr >= minAddr; )
            {
                Native.MEMORY_BASIC_INFORMATION mbi;
                if (Native.VirtualQueryEx(_hProc, new IntPtr(addr), out mbi, new UIntPtr(mbiSize)) == UIntPtr.Zero)
                    break;
                if (mbi.State == Native.MEM_FREE)
                {
                    IntPtr p = Native.VirtualAllocEx(_hProc, new IntPtr(addr), new UIntPtr((uint)size),
                        Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
                    if (p != IntPtr.Zero) return p.ToInt64();
                }
                long regBase = mbi.BaseAddress.ToInt64();
                long next = ((regBase > 0 ? regBase : addr) - 0x10000L) & ~0xFFFFL;
                addr = next < addr ? next : addr - 0x10000L;
            }
            return 0;
        }

        public bool SetGodMode(bool on) { return WriteCaveInt(Offsets.CaveGodFlag, on ? 1 : 0); }
        public bool SetOneHitKill(bool on) { return WriteCaveInt(Offsets.CaveOhkFlag, on ? 1 : 0); }
        public bool SetUnlimitedItems(bool on) { return WriteCaveInt(Offsets.CaveUnlimitedItemsFlag, on ? 1 : 0); }
        public bool SetNoReload(bool on) { return WriteCaveInt(Offsets.CaveNoReloadFlag, on ? 1 : 0); }
        public bool SetUnlimitedAmmo(bool on) { return WriteCaveInt(Offsets.CaveUnlimitedAmmoFlag, on ? 1 : 0); }

        public bool SetCVar(CVarInt cvar, bool on)
        {
            if (!IsAttached) return false;
            if (on) WriteBytesRaw(_baseAddr + Offsets.AllowAutoCvarReset.ValueRva, BitConverter.GetBytes(Offsets.AllowAutoCvarReset.ActiveVal));
            return WriteBytesRaw(_baseAddr + cvar.ValueRva, BitConverter.GetBytes(on ? cvar.ActiveVal : cvar.DefaultVal));
        }

        public bool SetPatch(BytePatch p, bool on)
        {
            if (!IsAttached) return false;
            long addr = _baseAddr + p.Rva;
            byte[] want = on ? p.Patched : p.Expected;
            byte[] cur = ReadBytes(_hProc, addr, want.Length);
            if (cur == null) return false;
            if (BytesEqual(cur, want)) return true;
            byte[] expCur = on ? p.Expected : p.Patched;
            if (!BytesEqual(cur, expCur)) return false;
            return WriteCodeBytes(addr, want);
        }

        public bool SetPatches(BytePatch[] list, bool on)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (!SetPatch(list[i], on))
                {
                    if (on) for (int j = i - 1; j >= 0; j--) SetPatch(list[j], false);
                    return false;
                }
            }
            return true;
        }

        private static bool IsValidPtr(long p)
        {
            return p >= 0x10000 && p <= 0x7FFFFFFFFFFF && (p & 7) == 0;
        }

        private bool ReadInt64(long addr, out long val)
        {
            val = 0;
            if (!IsValidPtr(addr)) return false;
            byte[] b = ReadBytes(_hProc, addr, 8);
            if (b == null) return false;
            val = BitConverter.ToInt64(b, 0);
            return true;
        }

        private long TryGetLocalPlayer()
        {
            if (!IsAttached) return 0;
            long gameLocal;
            if (!ReadInt64(_baseAddr + Offsets.GameLocalPtrRva, out gameLocal) || !IsValidPtr(gameLocal)) return 0;
            long player;
            if (!ReadInt64(gameLocal + Offsets.LocalPlayerOffset, out player) || !IsValidPtr(player)) return 0;
            long vt;
            if (!ReadInt64(player, out vt)) return 0;
            long vtRva = vt - _baseAddr;
            if (vtRva < Offsets.RdataStartRva || vtRva >= Offsets.DataStartRva || (vtRva & 7) != 0) return 0;
            return player;
        }

        private long FindEntityComponent(long entity, uint wantedVtableRva)
        {
            byte[] hdr = ReadBytes(_hProc, entity + 0x268, 12);
            if (hdr == null) return 0;
            long arrPtr = BitConverter.ToInt64(hdr, 0);
            int count = BitConverter.ToInt32(hdr, 8) & 0xFFFFFF;
            if (count <= 0 || count > 256 || !IsValidPtr(arrPtr)) return 0;
            byte[] ptrs = ReadBytes(_hProc, arrPtr, count * 8);
            if (ptrs == null) return 0;
            long wantVt = _baseAddr + wantedVtableRva;
            for (int i = 0; i < count; i++)
            {
                long cpnt = BitConverter.ToInt64(ptrs, i * 8);
                if (!IsValidPtr(cpnt)) continue;
                byte[] head = ReadBytes(_hProc, cpnt, 0x18);
                if (head == null) continue;
                if (BitConverter.ToInt64(head, 0) == wantVt && BitConverter.ToInt64(head, 0x10) == entity)
                    return cpnt;
            }
            return 0;
        }

        private long TryResolveRuneDeclPtr()
        {
            long player = TryGetLocalPlayer();
            if (player == 0) return 0;
            uint[] vts = new uint[] { Offsets.PowerSystemVtableRva, Offsets.CraftingVtableRva };
            int[] offs = new int[] { 0x498, 0xC0 };
            for (int i = 0; i < vts.Length; i++)
            {
                long cpnt = FindEntityComponent(player, vts[i]);
                if (cpnt == 0) continue;
                long cpntDecl;
                if (!ReadInt64(cpnt + 0x08, out cpntDecl) || !IsValidPtr(cpntDecl)) continue;
                long runeDecl;
                if (!ReadInt64(cpntDecl + offs[i], out runeDecl) || !IsValidPtr(runeDecl)) continue;
                long vt;
                if (!ReadInt64(runeDecl, out vt)) continue;
                long vtRva = vt - _baseAddr;
                if (vtRva >= Offsets.RdataStartRva && vtRva < Offsets.DataStartRva && (vtRva & 7) == 0)
                    return runeDecl;
            }
            return 0;
        }

        public long GetPlayerInventoryPtr()
        {
            if (!IsAttached) return 0;
            long player = TryGetLocalPlayer();
            if (player != 0)
            {
                long directInv = FindEntityComponent(player, Offsets.InventoryVtableRva);
                if (directInv != 0 && IsValidInventoryObject(directInv)) return directInv;
            }

            if (_caveAddr == 0) return 0;
            byte[] b = ReadBytes(_hProc, _caveAddr + Offsets.CavePlayerInvPtr, 8);
            if (b == null) return 0;
            long inv = BitConverter.ToInt64(b, 0);
            if (inv == 0) return 0;
            long owner;
            if (!IsValidInventoryObject(inv) || (player != 0 && (!ReadInt64(inv + 0x10, out owner) || owner != player)))
            {
                WriteBytesRaw(_caveAddr + Offsets.CavePlayerInvPtr, new byte[8]);
                return 0;
            }
            return inv;
        }

        private bool IsValidInventoryObject(long inv)
        {
            if (inv < 0x10000 || inv > 0x7FFFFFFFFFFF || (inv & 7) != 0) return false;
            byte[] head = ReadBytes(_hProc, inv, 0x48);
            byte[] coins = ReadBytes(_hProc, inv + 0x16C, 8);
            if (head == null || coins == null) return false;

            long vtRva = BitConverter.ToInt64(head, 0) - _baseAddr;
            if (vtRva < Offsets.RdataStartRva || vtRva >= Offsets.DataStartRva || (vtRva & 7) != 0) return false;

            long ent = BitConverter.ToInt64(head, 0x10);
            if (ent < 0x10000 || ent > 0x7FFFFFFFFFFF || (ent & 7) != 0) return false;
            byte[] entVt = ReadBytes(_hProc, ent, 8);
            if (entVt == null) return false;
            long entVtRva = BitConverter.ToInt64(entVt, 0) - _baseAddr;
            if (entVtRva < Offsets.RdataStartRva || entVtRva >= Offsets.DataStartRva || (entVtRva & 7) != 0) return false;

            long arrPtr = BitConverter.ToInt64(head, 0x38);
            int count = BitConverter.ToInt32(head, 0x40) & 0xFFFFFF;
            if (count < 0 || count > 2048) return false;
            if (count > 0 && (arrPtr < 0x10000 || arrPtr > 0x7FFFFFFFFFFF || (arrPtr & 7) != 0)) return false;

            int earned = BitConverter.ToInt32(coins, 0);
            int spent = BitConverter.ToInt32(coins, 4);
            return earned >= 0 && spent >= 0 && earned >= spent;
        }

        public bool TryReadCoins(out int coins)
        {
            coins = 0;
            long inv = GetPlayerInventoryPtr();
            if (inv == 0) return false;
            byte[] b = ReadBytes(_hProc, inv + 0x16C, 8);
            if (b == null) return false;
            int earned = BitConverter.ToInt32(b, 0);
            int spent = BitConverter.ToInt32(b, 4);
            coins = earned - spent;
            return true;
        }

        public bool TrySetCoins(int targetCoins)
        {
            long inv = GetPlayerInventoryPtr();
            if (inv == 0) return false;
            byte[] b = ReadBytes(_hProc, inv + 0x170, 4);
            if (b == null) return false;
            int spent = BitConverter.ToInt32(b, 0);
            long newEarned = (long)targetCoins + spent;
            if (newEarned > int.MaxValue) newEarned = int.MaxValue;
            if (newEarned < 0) newEarned = 0;
            return WriteBytesRaw(inv + 0x16C, BitConverter.GetBytes((int)newEarned));
        }

        // Scans arkCpntInventory item array ([inv+0x38], count=[inv+0x40]&0xFFFFFF, stride 0x38) for rune item(s)
        // Prefers exact m_runeDecl pointer from arkCpntPlayerPowerSystem/arkCpntBoneCharmCrafting; falls back to name scan
        public bool TrySetRunes(int targetRunes, out string info)
        {
            info = "";
            long inv = GetPlayerInventoryPtr();
            if (inv == 0) { info = "请先载入存档进入游戏场景（或按 J 打开一次日志）"; return false; }

            byte[] hdr = ReadBytes(_hProc, inv + 0x38, 12);
            if (hdr == null) { info = "读取背包数组头失败"; return false; }
            long arrPtr = BitConverter.ToInt64(hdr, 0);
            int count = BitConverter.ToInt32(hdr, 8) & 0xFFFFFF;
            if (arrPtr == 0 || count <= 0 || count > 512)
            {
                info = "背包为空或尚未加载进存档";
                return false;
            }

            long exactRuneDecl = TryResolveRuneDeclPtr();
            int updated = 0;
            var foundNames = new List<string>();
            for (int i = 0; i < count; i++)
            {
                long entryAddr = arrPtr + (long)i * 0x38;
                byte[] entry = ReadBytes(_hProc, entryAddr, 0x30);
                if (entry == null) continue;
                long declPtr = BitConverter.ToInt64(entry, 0);
                int qty = BitConverter.ToInt32(entry, 0x20);
                if (declPtr == 0) continue;

                string name = exactRuneDecl != 0
                    ? (declPtr == exactRuneDecl ? "Rune" : null)
                    : MatchRuneDeclName(declPtr);
                if (name != null)
                {
                    if (WriteBytesRaw(entryAddr + 0x20, BitConverter.GetBytes(targetRunes)))
                    {
                        updated++;
                        foundNames.Add(name + "(" + qty + "->" + targetRunes + ")");
                    }
                }
            }

            if (updated > 0)
            {
                info = "已修改符文: " + string.Join(", ", foundNames);
                return true;
            }
            info = string.Format("背包共扫描 {0} 项，未匹配到符文（身上至少持有 1 个符文后再点此按钮）", count);
            return false;
        }

        private string MatchRuneDeclName(long declPtr)
        {
            byte[] declBytes = ReadBytes(_hProc, declPtr, 0x30);
            if (declBytes == null) return null;
            for (int off = 0x08; off <= 0x20; off += 8)
            {
                long p1 = BitConverter.ToInt64(declBytes, off);
                if (p1 < 0x10000 || p1 > 0x7FFFFFFFFFFF) continue;
                string s1 = ReadAsciiZ(p1, 96);
                if (IsRuneDeclName(s1)) return s1;

                byte[] sub = ReadBytes(_hProc, p1, 0x28);
                if (sub == null) continue;
                for (int off2 = 0x00; off2 <= 0x20; off2 += 8)
                {
                    long p2 = BitConverter.ToInt64(sub, off2);
                    if (p2 < 0x10000 || p2 > 0x7FFFFFFFFFFF) continue;
                    string s2 = ReadAsciiZ(p2, 96);
                    if (IsRuneDeclName(s2)) return s2;
                }
            }
            return null;
        }

        private static bool IsRuneDeclName(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length < 4) return false;
            string lower = s.ToLowerInvariant();
            if (lower == "rune") return true;
            if (lower.IndexOf('/') < 0 && lower.IndexOf('_') < 0) return false;
            return lower.Contains("rune") && !lower.Contains("bone") && !lower.Contains("charm")
                && !lower.Contains("blueprint") && !lower.Contains("craft");
        }

        private string ReadAsciiZ(long addr, int maxLen)
        {
            byte[] b = ReadBytes(_hProc, addr, maxLen);
            if (b == null) return null;
            int len = 0;
            while (len < b.Length && b[len] != 0)
            {
                if (b[len] < 0x20 || b[len] > 0x7E) return null;
                len++;
            }
            return len == 0 ? null : Encoding.ASCII.GetString(b, 0, len);
        }

        private bool WriteCaveInt(int offset, int val)
        {
            if (!IsAttached || _caveAddr == 0) return false;
            return WriteBytesRaw(_caveAddr + offset, BitConverter.GetBytes(val));
        }

        private byte[] ReadBytes(IntPtr h, long addr, int size)
        {
            byte[] buf = new byte[size];
            IntPtr read;
            return Native.ReadProcessMemory(h, new IntPtr(addr), buf, size, out read) && read.ToInt32() == size ? buf : null;
        }

        private bool WriteBytesRaw(long addr, byte[] data)
        {
            IntPtr written;
            return Native.WriteProcessMemory(_hProc, new IntPtr(addr), data, data.Length, out written) && written.ToInt32() == data.Length;
        }

        private bool WriteCodeBytes(long addr, byte[] data)
        {
            uint oldProt;
            if (!Native.VirtualProtectEx(_hProc, new IntPtr(addr), new UIntPtr((uint)data.Length), Native.PAGE_EXECUTE_READWRITE, out oldProt))
                return false;
            bool ok = WriteBytesRaw(addr, data);
            uint tmp;
            Native.VirtualProtectEx(_hProc, new IntPtr(addr), new UIntPtr((uint)data.Length), oldProt, out tmp);
            Native.FlushInstructionCache(_hProc, new IntPtr(addr), new UIntPtr((uint)data.Length));
            return ok;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private void ResetPatchesAndCVars()
        {
            foreach (var cv in Offsets.AllCVars) SetCVar(cv, false);
            SetPatch(Offsets.Oxygen, false);
            SetPatches(Offsets.Invisibility, false);
            SetPatch(Offsets.HealthPotions, false);
            SetPatch(Offsets.ManaPotions, false);
        }

        public void RestoreAll()
        {
            if (!IsAttached) return;
            try
            {
                SetGodMode(false);
                SetOneHitKill(false);
                SetUnlimitedItems(false);
                SetNoReload(false);
                SetUnlimitedAmmo(false);
                ResetPatchesAndCVars();

                if (_hooksInstalled)
                {
                    WriteCodeBytes(_baseAddr + Offsets.DamageHookRva, Offsets.DamageHookOrig);
                    WriteCodeBytes(_baseAddr + Offsets.GetCoinsHookRva, Offsets.GetCoinsHookOrig);
                    WriteCodeBytes(_baseAddr + Offsets.ItemRemoveHookRva, Offsets.ItemRemoveHookOrig);
                    WriteCodeBytes(_baseAddr + Offsets.AmmoHookRva, Offsets.AmmoHookOrig);
                    _hooksInstalled = false;
                    // Wait briefly so any game thread currently inside the code cave finishes before freeing
                    System.Threading.Thread.Sleep(50);
                }
                if (_caveAddr != 0)
                {
                    Native.VirtualFreeEx(_hProc, new IntPtr(_caveAddr), UIntPtr.Zero, Native.MEM_RELEASE);
                    _caveAddr = 0;
                }
            }
            catch { }
        }

        public void Detach(bool restore)
        {
            if (restore) RestoreAll();
            if (_hProc != IntPtr.Zero)
            {
                Native.CloseHandle(_hProc);
                _hProc = IntPtr.Zero;
            }
            _pid = 0; _baseAddr = 0; _caveAddr = 0; _hooksInstalled = false;
        }

        public void Dispose() { Detach(true); }
    }

    sealed class TrainerSounds : IDisposable
    {
        private readonly System.Media.SoundPlayer _on;
        private readonly System.Media.SoundPlayer _off;
        private readonly System.Media.SoundPlayer _fail;

        public TrainerSounds()
        {
            _on = MakePlayer(new[] { Tuple.Create(880.0, 65), Tuple.Create(1174.66, 115) });
            _off = MakePlayer(new[] { Tuple.Create(659.25, 65), Tuple.Create(440.0, 115) });
            _fail = MakePlayer(new[] { Tuple.Create(260.0, 140) });
        }

        public void PlayOn() { TryPlay(_on); }
        public void PlayOff() { TryPlay(_off); }
        public void PlayFail() { TryPlay(_fail); }

        private static void TryPlay(System.Media.SoundPlayer p)
        {
            try { if (p != null) p.Play(); } catch { }
        }

        private static System.Media.SoundPlayer MakePlayer(Tuple<double, int>[] notes)
        {
            const int sr = 44100;
            int totalSamples = 0;
            foreach (var n in notes) totalSamples += sr * n.Item2 / 1000;
            int dataBytes = totalSamples * 2;
            byte[] wav = new byte[44 + dataBytes];

            Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
            BitConverter.GetBytes(36 + dataBytes).CopyTo(wav, 4);
            Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(wav, 8);
            BitConverter.GetBytes(16).CopyTo(wav, 16);
            BitConverter.GetBytes((short)1).CopyTo(wav, 20);
            BitConverter.GetBytes((short)1).CopyTo(wav, 22);
            BitConverter.GetBytes(sr).CopyTo(wav, 24);
            BitConverter.GetBytes(sr * 2).CopyTo(wav, 28);
            BitConverter.GetBytes((short)2).CopyTo(wav, 32);
            BitConverter.GetBytes((short)16).CopyTo(wav, 34);
            Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
            BitConverter.GetBytes(dataBytes).CopyTo(wav, 40);

            int pos = 44;
            foreach (var n in notes)
            {
                double freq = n.Item1;
                int count = sr * n.Item2 / 1000;
                double dur = count / (double)sr;
                for (int i = 0; i < count; i++)
                {
                    double t = i / (double)sr;
                    double env = Math.Exp(-4.5 * t / dur);
                    if (i < 180) env *= i / 180.0; // 4ms anti-click fade-in
                    if (count - i < 180) env *= (count - i) / 180.0; // 4ms fade-out
                    double wave = 0.85 * Math.Sin(2.0 * Math.PI * freq * t) + 0.15 * Math.Sin(4.0 * Math.PI * freq * t);
                    short sample = (short)(wave * env * 0.22 * short.MaxValue);
                    wav[pos++] = (byte)(sample & 0xFF);
                    wav[pos++] = (byte)((sample >> 8) & 0xFF);
                }
            }

            var sp = new System.Media.SoundPlayer(new MemoryStream(wav));
            sp.Load();
            return sp;
        }

        public void Dispose()
        {
            if (_on != null) _on.Dispose();
            if (_off != null) _off.Dispose();
            if (_fail != null) _fail.Dispose();
        }
    }

    sealed class MainForm : Form
    {
        private readonly GameTrainer _trainer = new GameTrainer();
        private readonly TrainerSounds _sounds = new TrainerSounds();
        private readonly Timer _pollTimer = new Timer();
        private readonly Label _lblStatus = new Label();
        private readonly Label _lblCoins = new Label();
        private readonly TextBox _txtCoins = new TextBox();
        private readonly TextBox _txtRunes = new TextBox();
        private readonly Label _lblActionMsg = new Label();
        private readonly Dictionary<int, Tuple<Keys, CheckBox>> _hotkeyBoxes = new Dictionary<int, Tuple<Keys, CheckBox>>();
        private readonly List<Tuple<CheckBox, Func<bool, bool>>> _bindings = new List<Tuple<CheckBox, Func<bool, bool>>>();
        private int _nextHotkeyId = 1;
        private bool _suppressCheckEvent;

        public MainForm()
        {
            Text = "羞辱 2 专属修改器 (Steam build 17576867)";
            ClientSize = new Size(490, 625);
            AutoScroll = true;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 26, 32);
            ForeColor = Color.FromArgb(232, 236, 242);
            Font = new Font("Microsoft YaHei UI", 9.5f);

            int y = 12;
            _lblStatus.SetBounds(14, y, 460, 24);
            _lblStatus.ForeColor = Color.FromArgb(255, 204, 102);
            _lblStatus.Text = _trainer.StatusText;
            Controls.Add(_lblStatus);
            y += 30;

            AddSection("核心功能（全局快捷键 Ctrl+F1~F11，不冲突 F5/F9 快速存读档）", ref y);
            AddToggle("[Ctrl+F1]  无限生命 (God Mode)", Keys.F1, ref y, on => _trainer.SetGodMode(on));
            AddToggle("[Ctrl+F2]  无限魔力 (Unlimited Mana)", Keys.F2, ref y, on => _trainer.SetCVar(Offsets.ManaEnable, on));
            AddToggle("[Ctrl+F3]  无限氧气 (Unlimited Oxygen)", Keys.F3, ref y, on => _trainer.SetPatch(Offsets.Oxygen, on));
            AddToggle("[Ctrl+F4]  隐身模式 (无视视觉/贴脸/奔跑，不涨警觉条)", Keys.F4, ref y, on => _trainer.SetPatches(Offsets.Invisibility, on));
            AddToggle("[Ctrl+F5]  无限生命药水 (Health Potions)", Keys.F5, ref y, on => _trainer.SetPatch(Offsets.HealthPotions, on));
            AddToggle("[Ctrl+F6]  无限魔力药水 (Mana Potions)", Keys.F6, ref y, on => _trainer.SetPatch(Offsets.ManaPotions, on));
            AddToggle("[Ctrl+F7]  无需装弹 (No Reload)", Keys.F7, ref y, on => _trainer.SetNoReload(on));
            AddToggle("[Ctrl+F8]  无限弹药与投掷物 (Ammo & Throwables)", Keys.F8, ref y, on => _trainer.SetUnlimitedAmmo(on));
            AddToggle("[Ctrl+F9]  无限符文 / 全背包物品不减", Keys.F9, ref y, on => _trainer.SetUnlimitedItems(on));
            AddToggle("[Ctrl+F10] 一击必杀 (One-Hit Kills)", Keys.F10, ref y, on => _trainer.SetOneHitKill(on));
            AddToggle("[Ctrl+F11] 技能无冷却 (No Power Cooldown)", Keys.F11, ref y, on => _trainer.SetCVar(Offsets.PowerCooldown, on));

            y += 6;
            AddSection("额外引擎增强", ref y);
            AddToggle("瞬移零延迟 (Instant Blink)", Keys.None, ref y, on => _trainer.SetCVar(Offsets.InstantBlink, on));
            AddToggle("无限肾上腺素 (Adrenaline Full Forever)", Keys.None, ref y, on => _trainer.SetCVar(Offsets.AdrenalineForever, on));
            AddToggle("时间扭曲永久持续 (Bend Time Forever)", Keys.None, ref y, on => _trainer.SetCVar(Offsets.BendTimeForever, on));
            AddToggle("静止敌人时间 (Stop Time - 玩家可自由行动)", Keys.None, ref y, on => _trainer.SetCVar(Offsets.StopTime, on));

            y += 6;
            AddSection("金币 / 符文修改（载入存档后自动识别背包）", ref y);

            _lblCoins.SetBounds(18, y + 3, 150, 22);
            _lblCoins.Text = "当前金币: 未载入存档";
            _lblCoins.ForeColor = Color.FromArgb(160, 210, 255);
            Controls.Add(_lblCoins);

            _txtCoins.SetBounds(175, y, 110, 24);
            _txtCoins.Text = "99999";
            _txtCoins.BackColor = Color.FromArgb(38, 42, 52);
            _txtCoins.ForeColor = Color.White;
            Controls.Add(_txtCoins);

            var btnCoins = MakeBtn("设置金币", 295, y - 1, 145);
            btnCoins.Click += (s, e) =>
            {
                int v;
                if (!int.TryParse(_txtCoins.Text.Trim(), out v) || v < 0) { _sounds.PlayFail(); _lblActionMsg.Text = "请输入有效非负整数"; return; }
                if (_trainer.TrySetCoins(v)) { _sounds.PlayOn(); _lblActionMsg.Text = "已将金币设置为 " + v; }
                else { _sounds.PlayFail(); _lblActionMsg.Text = "尚未识别到玩家背包：请先载入存档进入游戏场景"; }
            };
            Controls.Add(btnCoins);
            y += 32;

            var lblRunes = new Label { Text = "符文目标数:", Bounds = new Rectangle(18, y + 3, 150, 22) };
            Controls.Add(lblRunes);

            _txtRunes.SetBounds(175, y, 110, 24);
            _txtRunes.Text = "99";
            _txtRunes.BackColor = Color.FromArgb(38, 42, 52);
            _txtRunes.ForeColor = Color.White;
            Controls.Add(_txtRunes);

            var btnRunes = MakeBtn("设为最大符文", 295, y - 1, 145);
            btnRunes.Click += (s, e) =>
            {
                int v;
                if (!int.TryParse(_txtRunes.Text.Trim(), out v) || v < 1 || v > 9999) { _sounds.PlayFail(); _lblActionMsg.Text = "符文数量请输入 1~9999 的整数"; return; }
                string msg;
                if (_trainer.TrySetRunes(v, out msg)) _sounds.PlayOn(); else _sounds.PlayFail();
                _lblActionMsg.Text = msg;
            };
            Controls.Add(btnRunes);
            y += 32;

            _lblActionMsg.SetBounds(18, y, 425, 36);
            _lblActionMsg.ForeColor = Color.FromArgb(144, 238, 144);
            _lblActionMsg.Text = "提示：关闭修改器时会自动还原所有游戏内存，安全不留残留。";
            Controls.Add(_lblActionMsg);

            _pollTimer.Interval = 800;
            _pollTimer.Tick += (s, e) => PollGame();
            _pollTimer.Start();
            PollGame();
        }

        private void AddSection(string title, ref int y)
        {
            var lbl = new Label
            {
                Text = title,
                Bounds = new Rectangle(14, y, 460, 20),
                ForeColor = Color.FromArgb(130, 180, 255),
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold)
            };
            Controls.Add(lbl);
            y += 22;
        }

        private void AddToggle(string label, Keys vk, ref int y, Func<bool, bool> apply)
        {
            var cb = new CheckBox
            {
                Text = label,
                Bounds = new Rectangle(20, y, 450, 24),
                ForeColor = Color.FromArgb(232, 236, 242),
                FlatStyle = FlatStyle.Flat
            };
            cb.CheckedChanged += (s, e) =>
            {
                if (_suppressCheckEvent) return;
                if (!_trainer.IsAttached)
                {
                    if (cb.Checked) _sounds.PlayOn(); else _sounds.PlayOff();
                    return;
                }
                if (apply(cb.Checked))
                {
                    if (cb.Checked) _sounds.PlayOn(); else _sounds.PlayOff();
                }
                else
                {
                    _suppressCheckEvent = true;
                    cb.Checked = !cb.Checked;
                    _suppressCheckEvent = false;
                    _sounds.PlayFail();
                    _lblActionMsg.Text = "写入失败，已自动恢复开关状态：" + label;
                }
            };
            Controls.Add(cb);
            _bindings.Add(Tuple.Create(cb, apply));
            if (vk != Keys.None) _hotkeyBoxes[_nextHotkeyId++] = Tuple.Create(vk, cb);
            y += 24;
        }

        private Button MakeBtn(string text, int x, int y, int w)
        {
            return new Button
            {
                Text = text,
                Bounds = new Rectangle(x, y, w, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(54, 96, 168),
                ForeColor = Color.White
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var conflicts = new List<string>();
            foreach (var kv in _hotkeyBoxes)
            {
                if (!Native.RegisterHotKey(Handle, kv.Key, Native.MOD_CONTROL | Native.MOD_NOREPEAT, (uint)kv.Value.Item1))
                    conflicts.Add("Ctrl+" + kv.Value.Item1);
            }
            if (conflicts.Count > 0)
                _lblActionMsg.Text = "部分热键被其他软件占用(仍可鼠标勾选): " + string.Join(", ", conflicts);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                Tuple<Keys, CheckBox> entry;
                if (_hotkeyBoxes.TryGetValue(id, out entry))
                {
                    entry.Item2.Checked = !entry.Item2.Checked;
                }
            }
            base.WndProc(ref m);
        }

        private bool _wasAttached;
        private void PollGame()
        {
            bool attached = _trainer.TryAttach();
            _lblStatus.Text = _trainer.StatusText;
            _lblStatus.ForeColor = attached ? Color.FromArgb(110, 230, 140) : Color.FromArgb(255, 204, 102);

            if (attached && !_wasAttached)
            {
                // Re-apply checked boxes when game attaches
                foreach (var b in _bindings)
                {
                    if (b.Item1.Checked && !b.Item2(true))
                    {
                        _suppressCheckEvent = true;
                        b.Item1.Checked = false;
                        _suppressCheckEvent = false;
                        _lblActionMsg.Text = "挂载后应用失败，已关闭：" + b.Item1.Text;
                    }
                }
            }
            _wasAttached = attached;

            int coins;
            if (attached && _trainer.TryReadCoins(out coins))
                _lblCoins.Text = "当前金币: " + coins;
            else
                _lblCoins.Text = "当前金币: 未载入存档";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _pollTimer.Stop();
            foreach (var id in _hotkeyBoxes.Keys) Native.UnregisterHotKey(Handle, id);
            _trainer.Dispose();
            _sounds.Dispose();
            base.OnFormClosing(e);
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            // Offline self-check mode: verify every patch RVA and expected bytes against Dishonored2.exe on disk
            if (args.Length >= 2 && args[0] == "--verify-exe")
            {
                return VerifyExeOnDisk(args[1]);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool createdNew;
            using (var mutex = new System.Threading.Mutex(true, "Local\\Dishonored2Trainer_17576867", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("羞辱 2 修改器已在运行中，请勿重复打开。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                Application.Run(new MainForm());
            }
            return 0;
        }

        static int VerifyExeOnDisk(string exePath)
        {
            if (!File.Exists(exePath)) { Console.Error.WriteLine("File not found: " + exePath); return 2; }
            byte[] data = File.ReadAllBytes(exePath);
            if (data.Length < 0x400) { Console.Error.WriteLine("Invalid PE file"); return 2; }
            int pe = BitConverter.ToInt32(data, 0x3C);
            int numSec = BitConverter.ToUInt16(data, pe + 6);
            int optSize = BitConverter.ToUInt16(data, pe + 20);
            int secTbl = pe + 24 + optSize;

            long imgBase = BitConverter.ToInt64(data, pe + 48);
            uint[] sVA = new uint[numSec];
            uint[] sVSize = new uint[numSec];
            uint[] sRaw = new uint[numSec];
            uint[] sSize = new uint[numSec];
            uint textVA = 0, textEndVA = 0, rdataVA = 0, rdataEndVA = 0, rdataRaw = 0, dataVA = 0, dataEndVA = 0;
            for (int i = 0; i < numSec; i++)
            {
                int o = secTbl + i * 40;
                string sName = Encoding.ASCII.GetString(data, o, 8).TrimEnd('\0');
                sVSize[i] = BitConverter.ToUInt32(data, o + 8);
                sVA[i] = BitConverter.ToUInt32(data, o + 12);
                sSize[i] = BitConverter.ToUInt32(data, o + 16);
                sRaw[i] = BitConverter.ToUInt32(data, o + 20);
                if (sName == ".text") { textVA = sVA[i]; textEndVA = sVA[i] + Math.Max(sVSize[i], sSize[i]); }
                if (sName == ".rdata") { rdataVA = sVA[i]; rdataRaw = sRaw[i]; rdataEndVA = sVA[i] + sSize[i]; }
                if (sName == ".data") { dataVA = sVA[i]; dataEndVA = sVA[i] + Math.Max(sVSize[i], sSize[i]); }
            }

            int passed = 0, failed = 0;
            foreach (var t in Offsets.AllVerifyTargets())
            {
                int fo = -1;
                for (int i = 0; i < numSec; i++)
                    if (t.Item2 >= sVA[i] && t.Item2 < sVA[i] + sSize[i]) { fo = (int)(sRaw[i] + (t.Item2 - sVA[i])); break; }

                bool ok = fo >= 0 && fo + t.Item3.Length <= data.Length;
                if (ok)
                {
                    for (int j = 0; j < t.Item3.Length; j++)
                        if (data[fo + j] != t.Item3[j]) { ok = false; break; }
                }
                Console.WriteLine("[{0}] 0x{1:X8} ({2} bytes) {3}", ok ? "PASS" : "FAIL", t.Item2, t.Item3.Length, t.Item1);
                if (ok) passed++; else failed++;
            }

            // Self-test section bounds, g_gameLocal & all live CVar RVAs
            bool secOk = rdataVA == Offsets.RdataStartRva && dataVA == Offsets.DataStartRva
                && Offsets.GameLocalPtrRva >= dataVA && Offsets.GameLocalPtrRva + 8 <= dataEndVA;
            foreach (var cv in Offsets.AllCVars)
                if (cv.ValueRva < dataVA || cv.ValueRva + 4 > dataEndVA) secOk = false;
            Console.WriteLine("[{0}] Section, g_gameLocal & 7 CVar bounds (.rdata=0x{1:X8}, .data=0x{2:X8}..0x{3:X8})",
                secOk ? "PASS" : "FAIL", rdataVA, dataVA, dataEndVA);
            if (secOk) passed++; else failed++;

            // Self-test RTTI vtables & shared ConsumeMagazineAmmo slot (+0x140)
            uint[] vts = new uint[]
            {
                Offsets.InventoryVtableRva, Offsets.PowerSystemVtableRva, Offsets.CraftingVtableRva,
                Offsets.ThrowableVtableRva, Offsets.PlaceableVtableRva
            };
            bool vtOk = true;
            foreach (uint vt in vts)
            {
                if (vt < rdataVA || vt + 0x148 > rdataEndVA) { vtOk = false; break; }
                int fo = (int)(rdataRaw + (vt - rdataVA));
                long slot0Rva = BitConverter.ToInt64(data, fo) - imgBase;
                if (slot0Rva < textVA || slot0Rva >= textEndVA) { vtOk = false; break; }
            }
            if (vtOk)
            {
                long throwSlot = BitConverter.ToInt64(data, (int)(rdataRaw + (Offsets.ThrowableVtableRva + 0x140u - rdataVA))) - imgBase;
                long placeSlot = BitConverter.ToInt64(data, (int)(rdataRaw + (Offsets.PlaceableVtableRva + 0x140u - rdataVA))) - imgBase;
                vtOk = throwSlot == Offsets.ConsumeMagFuncRva && placeSlot == Offsets.ConsumeMagFuncRva;
            }
            Console.WriteLine("[{0}] RTTI vtables & Throwable/Placeable +0x140 -> 0x{1:X8}", vtOk ? "PASS" : "FAIL", Offsets.ConsumeMagFuncRva);
            if (vtOk) passed++; else failed++;

            // Self-test x64 code-cave assembly RIP displacements, branch targets & WAV synthesis
            long testBase = 0x140000000L, testCave = testBase + 0x05000000L;
            byte[] cave = GameTrainer.BuildCodeCave(testCave, testBase);
            bool caveOk = 0x045 + cave[0x044] == 0x057
                && 0x04C + BitConverter.ToInt32(cave, 0x047) == Offsets.CaveGodFlag
                && cave[0x052] == 0xE9 && (testCave + 0x057 + BitConverter.ToInt32(cave, 0x053)) == testBase + Offsets.DamagePlayerRetRva
                && 0x05E + BitConverter.ToInt32(cave, 0x059) == Offsets.CaveOhkFlag
                && 0x060 + cave[0x05F] == 0x06F
                && 0x066 + cave[0x065] == 0x06F
                && 0x06F + BitConverter.ToInt32(cave, 0x06B) == Offsets.CaveOhkDamageFloat
                && cave[0x06F] == 0xE9 && (testCave + 0x074 + BitConverter.ToInt32(cave, 0x070)) == testBase + Offsets.DamageNpcRetRva
                && 0x107 + BitConverter.ToInt32(cave, 0x103) == Offsets.CavePlayerInvPtr
                && 0x147 + BitConverter.ToInt32(cave, 0x142) == Offsets.CaveUnlimitedItemsFlag
                && 0x149 + cave[0x148] == 0x16D
                && 0x14E + cave[0x14D] == 0x16D
                && 0x155 + BitConverter.ToInt32(cave, 0x151) == Offsets.CaveGameLocalPtrAddr
                && 0x15D + cave[0x15C] == 0x16D
                && 0x16A + cave[0x169] == 0x16D
                && cave[0x173] == 0xE9 && (testCave + 0x178 + BitConverter.ToInt32(cave, 0x174)) == testBase + Offsets.ItemRemoveRetRva
                && 0x18E + cave[0x18D] == 0x1E4
                && 0x195 + BitConverter.ToInt32(cave, 0x191) == Offsets.CaveGameLocalPtrAddr
                && 0x19D + cave[0x19C] == 0x1E4
                && 0x1AA + cave[0x1A9] == 0x1E4
                && 0x1B1 + BitConverter.ToInt32(cave, 0x1AC) == Offsets.CaveNoReloadFlag
                && 0x1B3 + cave[0x1B2] == 0x1DF
                && 0x1BA + BitConverter.ToInt32(cave, 0x1B5) == Offsets.CaveUnlimitedAmmoFlag
                && 0x1BC + cave[0x1BB] == 0x1E4
                && 0x1C6 + BitConverter.ToInt32(cave, 0x1C2) == Offsets.CaveThrowableVtable
                && 0x1C8 + cave[0x1C7] == 0x1DF
                && 0x1CF + BitConverter.ToInt32(cave, 0x1CB) == Offsets.CavePlaceableVtable
                && 0x1D1 + cave[0x1D0] == 0x1DF
                && cave[0x1DF] == 0xE9 && (testCave + 0x1E4 + BitConverter.ToInt32(cave, 0x1E0)) == testBase + Offsets.AmmoSkipRemoveRetRva
                && cave[0x1E7] == 0xE9 && (testCave + 0x1EC + BitConverter.ToInt32(cave, 0x1E8)) == testBase + Offsets.AmmoNormalRetRva;
            using (new TrainerSounds()) { }
            Console.WriteLine("[{0}] Code-cave x64 RIP/JMP self-test & WAV synthesis", caveOk ? "PASS" : "FAIL");
            if (caveOk) passed++; else failed++;

            Console.WriteLine("Summary: {0} passed, {1} failed (exe size={2})", passed, failed, data.Length);
            return failed == 0 ? 0 : 1;
        }
    }
}
