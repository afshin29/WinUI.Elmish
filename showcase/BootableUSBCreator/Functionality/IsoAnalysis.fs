module BootableUSBCreator.IsoAnalysis

// NuGet: DiscUtils.Iso9660, DiscUtils.Udf  (both pull in DiscUtils.Core)

open System
open System.IO
open DiscUtils
open DiscUtils.Iso9660
open DiscUtils.Udf

// ───────────────────────── Model ─────────────────────────

type IsoKind =
    /// Windows installation media. The flag says whether install.wim/.esd exceeds the FAT32 4 GiB file limit.
    | Windows of hasLargeWim: bool
    /// Has an MBR with a partition entry in sector 0, so it can be written raw (DD mode)
    | LinuxHybrid
    /// Bootable through El Torito or EFI files only: extract the files and install a bootloader
    | LinuxOther

type IsoInfo =
    {
        Path: string
        SizeBytes: uint64
        LargestFileBytes: uint64
        Label: string
        Kind: IsoKind
        BiosBootable: bool
        UefiBootable: bool
    }

// ───────────────────────── Raw helpers ─────────────────────────

let private sectorSize = 2048L

/// Reads up to `count` bytes at `offset`. Returns None when the offset is past the end of the stream.
let private readBytes (s: Stream) (offset: int64) (count: int) : byte[] option =
    if offset < 0L || offset >= s.Length then
        None
    else
        let count = int (min (int64 count) (s.Length - offset))
        s.Seek(offset, SeekOrigin.Begin) |> ignore
        let buf = Array.zeroCreate<byte> count
        let mutable read = 0
        let mutable eof = false

        while read < count && not eof do
            let n = s.Read(buf, read, count - read)
            if n = 0 then eof <- true else read <- read + n

        Some(Array.sub buf 0 read)

// ───────────────────────── ISO 9660 volume descriptors ─────────────────────────

/// Walks the volume descriptor set (starts at sector 16).
/// Returns the primary volume label and the El Torito boot catalog sector, if any.
let private scanDescriptors (s: Stream) : string * uint32 option =
    let mutable label = ""
    let mutable catalog = None
    let mutable sector = 16L
    let mutable fin = false

    while not fin && sector < 16L + 32L do
        match readBytes s (sector * sectorSize) (int sectorSize) with
        | Some d when d.Length = int sectorSize && Text.Encoding.ASCII.GetString(d, 1, 5) = "CD001" ->
            match d.[0] with
            | 0uy when Text.Encoding.ASCII.GetString(d, 7, 23) = "EL TORITO SPECIFICATION" ->
                // Boot Record Volume Descriptor: absolute sector of the boot catalog at offset 0x47
                catalog <- Some(BitConverter.ToUInt32(d, 0x47))
            | 1uy when label = "" ->
                // Primary Volume Descriptor: volume identifier at offset 40, 32 bytes
                label <- Text.Encoding.ASCII.GetString(d, 40, 32).Trim([| ' '; '\000' |])
            | 255uy -> fin <- true // terminator
            | _ -> ()

            sector <- sector + 1L
        | _ -> fin <- true

    label, catalog

/// Platform IDs of every bootable entry in an El Torito boot catalog.
/// 0x00 = x86 BIOS, 0xEF = EFI, 0x01 = PowerPC, 0x02 = Mac.
let private bootPlatforms (cat: byte[]) : byte list =
    let entryCount = cat.Length / 32

    // Entry 0 must be the validation entry: header id 1 and key bytes 55 AA
    if entryCount < 2 || cat.[0] <> 1uy || cat.[30] <> 0x55uy || cat.[31] <> 0xAAuy then
        []
    else
        let found = ResizeArray<byte>()

        // Entry 1: initial/default entry, uses the validation entry's platform
        if cat.[32] = 0x88uy then
            found.Add cat.[1]

        // Entry 2+: section headers (0x90 = more follow, 0x91 = last), each followed by N entries
        let mutable i = 2
        let mutable fin = false

        while not fin && i < entryCount do
            match cat.[i * 32] with
            | (0x90uy | 0x91uy) as header ->
                let platform = cat.[i * 32 + 1]
                let mutable remaining = int (BitConverter.ToUInt16(cat, i * 32 + 2))
                i <- i + 1

                while remaining > 0 && i < entryCount do
                    match cat.[i * 32] with
                    | 0x88uy ->
                        found.Add platform
                        remaining <- remaining - 1
                        i <- i + 1
                    | 0x00uy ->
                        remaining <- remaining - 1
                        i <- i + 1
                    | _ -> i <- i + 1 // extension entries (0x44) don't count

                if header = 0x91uy then
                    fin <- true
            | _ -> fin <- true

        List.ofSeq found

// ───────────────────────── isohybrid detection ─────────────────────────

/// True when sector 0 carries an MBR signature and at least one partition entry with a non-zero size.
/// Windows ISOs have an all-zero system area, so they never match.
let private isHybridMbr (s: Stream) : bool =
    match readBytes s 0L 512 with
    | Some b when b.Length = 512 && b.[510] = 0x55uy && b.[511] = 0xAAuy ->
        [ 0..3 ] |> List.exists (fun i -> BitConverter.ToUInt32(b, 446 + i * 16 + 12) <> 0u)
    | _ -> false

// ───────────────────────── File-system level facts ─────────────────────────

type private FsFacts =
    { /// Some hasLargeWim when the image looks like Windows installation media
      WindowsLargeWim: bool option
      HasEfiFiles: bool
      Label: string }

let private noFacts =
    { WindowsLargeWim = None
      HasEfiFiles = false
      Label = "" }

/// Windows ISOs keep their real content in UDF (the ISO 9660 view is only a placeholder),
/// so prefer UDF and fall back to ISO 9660 / Joliet / Rock Ridge.
let private openFileSystem (s: Stream) : DiscFileSystem option =
    try
        s.Position <- 0L

        if UdfReader.Detect s then
            s.Position <- 0L
            Some(new UdfReader(s) :> DiscFileSystem)
        else
            s.Position <- 0L

            if CDReader.Detect s then
                s.Position <- 0L
                Some(new CDReader(s, true) :> DiscFileSystem)
            else
                None
    with _ ->
        None

let private readFsFacts (fs: DiscFileSystem) : FsFacts =
    try
        let fatLimit = 0xFFFFFFFFL // FAT32 max file size is 4 GiB - 1 byte

        let wimLength =
            [ @"sources\install.wim"; @"sources\install.esd"; @"sources\install.swm" ]
            |> List.tryPick (fun p -> if fs.FileExists p then Some(fs.GetFileLength p) else None)

        let hasEfi =
            [ @"efi\boot\bootx64.efi"; @"efi\boot\bootia32.efi"; @"efi\boot\bootaa64.efi" ]
            |> List.exists fs.FileExists

        { WindowsLargeWim = wimLength |> Option.map (fun len -> len > fatLimit)
          HasEfiFiles = hasEfi
          Label = (try fs.VolumeLabel with _ -> "") }
    with _ ->
        noFacts


let private largestFile (fs: DiscFileSystem) =
    try
        fs.GetFiles("", "*", SearchOption.AllDirectories)
        |> Seq.fold (fun m p -> max m (uint64 (fs.GetFileLength p))) 0UL
    with
    | _ -> 0UL

// ───────────────────────── Public API ─────────────────────────

/// Inspects an ISO image without mounting it.
/// Unrecognised or corrupt content yields Kind = Unknown;
/// I/O problems (missing file, sharing violation) are raised as exceptions.
/// Blocking: run it on a background thread.
let analyzeIso (path: string) : IsoInfo option =
    use s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.RandomAccess)

    let size = uint64 s.Length
    let pvdLabel, catalogSector = scanDescriptors s

    // El Torito: which firmware types does the boot catalog declare?
    let platforms =
        match catalogSector with
        | Some sector ->
            match readBytes s (int64 sector * sectorSize) 4096 with
            | Some cat -> bootPlatforms cat
            | None -> []
        | None -> []

    let elToritoBios = platforms |> List.contains 0x00uy
    let elToritoEfi = platforms |> List.contains 0xEFuy

    let hybrid = isHybridMbr s

    let facts, largestFileSize =
        match openFileSystem s with
        | Some fs ->
            try
                let facts = readFsFacts fs
                let largestFileSize = largestFile fs

                (facts, largestFileSize)
            finally
                fs.Dispose()
        
        | None -> (noFacts, 0UL)

    let label =
        [ pvdLabel; facts.Label; Path.GetFileNameWithoutExtension path ]
        |> List.find (fun l -> not (String.IsNullOrWhiteSpace l))

    let uefi = elToritoEfi || facts.HasEfiFiles

    let kind =
        match facts.WindowsLargeWim with
        | Some large -> Some <| Windows large
        | None when hybrid -> Some LinuxHybrid
        | None when elToritoBios || uefi -> Some LinuxOther
        | None -> None

    kind
    |> Option.map (fun kind ->
        { 
            Path = path
            SizeBytes = size
            LargestFileBytes = largestFileSize
            Label = label
            Kind = kind
            BiosBootable = elToritoBios
            UefiBootable = uefi
        }
    )