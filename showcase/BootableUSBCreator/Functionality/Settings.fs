module BootableUSBCreator.Settings

open System

open BootableUSBCreator.IsoAnalysis
open BootableUSBCreator.Disk


type WriteMode =
    | Dd
    | Extract

type PartitionScheme =
    | GPT
    | MBR

type TargetSystem =
    | UEFI
    | BIOS
    | Both

type FileSystem =
    | Fat32
    | NTFS
    | ExFat


type WriteConfig =
    { 
        WriteMode: WriteMode
        Partition: PartitionScheme
        Target: TargetSystem
        FileSystem: FileSystem
        Label: string
        SanitizedLabel: string
        PersistenceMb: int
        VerifyAfterWrite: bool
    }


/// Makes a volume label valid for the given file system
/// (FAT32: max 11 chars, upper-case ASCII, no `" * + , . / : ; < = > ? [ \ ] |`).
let sanitizeLabel (fileSystem: FileSystem) (label: string) : string =
    let fatIllegal = "\"*+,./:;<=>?[\\]|"

    let build (map: char -> char) (maxLen: int) =
        let mapped = (System.String(label |> Seq.map map |> Seq.toArray)).Trim()
        let cut = if mapped.Length > maxLen then mapped.Substring(0, maxLen) else mapped
        cut.TrimEnd()

    match fileSystem with
    | Fat32 ->
        build
            (fun c ->
                if c < ' ' || c > '~' || fatIllegal.Contains c then
                    '_'
                else
                    Char.ToUpperInvariant c)
            11
    | NTFS -> build (fun c -> if Char.IsControl c then '_' else c) 32
    | ExFat -> build (fun c -> if Char.IsControl c then '_' else c) 15


let getDefaultConfig (iso: IsoInfo) : WriteConfig =
    let mode = if iso.Kind.IsLinuxHybrid then Dd else Extract

    // Prefer UEFI/GPT whenever the image supports it; legacy-BIOS-only images get MBR.
    let target, scheme =
        match iso.UefiBootable, iso.BiosBootable with
        | true, _ -> UEFI, GPT
        | false, true -> BIOS, MBR
        | false, false -> UEFI, GPT

    // FAT32 boots everywhere. A Windows install.wim over 4 GiB is split into .swm files
    // by the worker rather than by switching file system.
    let label =
        match sanitizeLabel Fat32 iso.Label with
        | "" -> "BOOTUSB"
        | l -> l

    {
        WriteMode = mode
        Partition = scheme
        Target = target
        FileSystem = Fat32
        Label = label
        SanitizedLabel = label
        PersistenceMb = 0
        VerifyAfterWrite = true
    }


module Validation =

    [<Literal>]
    let MiB = 1024UL * 1024UL
    
    [<Literal>]
    let fatLimit = 4_294_967_296UL

    // Non-Windows ISOs can't split big files; Windows splits install.wim in the worker
    let private fatBlocked (iso: IsoInfo) =
        not iso.Kind.IsWindows && iso.LargestFileBytes >= fatLimit

    let overhead (iso: IsoInfo) = max (64UL * MiB) (iso.SizeBytes / 50UL)

    let legalTargets (iso: IsoInfo) =
        [ if iso.UefiBootable && not (fatBlocked iso) then UEFI
          if iso.BiosBootable then BIOS
          if iso.UefiBootable && iso.BiosBootable && not (fatBlocked iso) then Both ]

    let legalModes (iso: IsoInfo) =
        [ if not (List.isEmpty (legalTargets iso)) then Extract
          if iso.Kind.IsLinuxHybrid then Dd ]

    let legalPartitions (target: TargetSystem) =
        match target with
        | UEFI -> [ GPT; MBR ]
        | BIOS | Both -> [ MBR ]

    let legalFileSystems (iso: IsoInfo) (target: TargetSystem) =
        match target with
        | UEFI | Both -> [ Fat32 ]
        | BIOS ->
            [ if not (fatBlocked iso) then Fat32
              NTFS
              if iso.Kind.IsWindows then ExFat ]

    let labelMaxLength =
        function Fat32 -> 11 | NTFS -> 32 | ExFat -> 15

    let maxPersistenceMb (iso: IsoInfo) (drive: DiskInfo) (c: WriteConfig) =
        if c.WriteMode.IsDd || iso.Kind.IsWindows then 0
        else
            let used = min drive.SizeBytes (iso.SizeBytes + overhead iso)
            int ((drive.SizeBytes - used) / MiB)

    // Keep the user's choice if still legal, otherwise fall back to the first legal option
    let private pick current options =
        if List.contains current options then current else List.head options

    let normalize (iso: IsoInfo) (drive: DiskInfo) (c: WriteConfig) : WriteConfig =
        let mode = pick c.WriteMode (legalModes iso)

        if mode.IsDd then
            // Leave the other fields untouched so switching back to Extract restores them
            { c with WriteMode = Dd }
        else
            let target = pick c.Target (legalTargets iso)
            let partition = pick c.Partition (legalPartitions target)
            let fs = pick c.FileSystem (legalFileSystems iso target)
            let c' = { c with WriteMode = mode; Target = target; Partition = partition; FileSystem = fs }

            { c' with
                SanitizedLabel = sanitizeLabel fs c.Label
                PersistenceMb = min c.PersistenceMb (maxPersistenceMb iso drive c') }