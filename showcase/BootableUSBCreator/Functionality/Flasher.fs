module BootableUSBCreator.Flasher

// NuGet: DiscUtils.Iso9660, DiscUtils.Udf (same as the ISO analysis)
//
// REQUIRES ADMINISTRATOR RIGHTS (raw disk access + diskpart). See the manifest note in the chat.
// DESTRUCTIVE: wipes the selected disk. Test on a spare stick or a VHD first.

open System
open System.ComponentModel
open System.Diagnostics
open System.IO
open System.Runtime.InteropServices
open System.Security.Principal
open System.Threading
open DiscUtils
open DiscUtils.Iso9660
open DiscUtils.Udf
open Microsoft.Win32.SafeHandles

open BootableUSBCreator.Disk
open BootableUSBCreator.IsoAnalysis
open BootableUSBCreator.Settings

// ───────────────────────── Progress model ─────────────────────────

[<RequireQualifiedAccess>]
type Phase =
    | Preparing
    | Writing
    | Verifying
    | Finishing

type FlashProgress =
    { Phase: Phase
      /// Overall progress, 0.0 .. 100.0
      Percent: float
      BytesDone: uint64
      BytesTotal: uint64
      /// Human readable status line, e.g. "Copying vmlinuz"
      Message: string }

// ───────────────────────── Native layer ─────────────────────────

module private Win32 =

    [<DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)>]
    extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint32 dwDesiredAccess,
        uint32 dwShareMode,
        nativeint lpSecurityAttributes,
        uint32 dwCreationDisposition,
        uint32 dwFlagsAndAttributes,
        nativeint hTemplateFile)

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool ReadFile(
        SafeFileHandle hFile,
        nativeint lpBuffer,
        uint32 nNumberOfBytesToRead,
        uint32& lpNumberOfBytesRead,
        nativeint lpOverlapped)

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool WriteFile(
        SafeFileHandle hFile,
        nativeint lpBuffer,
        uint32 nNumberOfBytesToWrite,
        uint32& lpNumberOfBytesWritten,
        nativeint lpOverlapped)

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool FlushFileBuffers(SafeFileHandle hFile)

    [<DllImport("kernel32.dll", SetLastError = true)>]
    extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint32 dwIoControlCode,
        byte[] lpInBuffer,
        uint32 nInBufferSize,
        byte[] lpOutBuffer,
        uint32 nOutBufferSize,
        uint32& lpBytesReturned,
        nativeint lpOverlapped)

    [<Literal>]
    let GENERIC_READ = 0x80000000u
    [<Literal>]
    let GENERIC_WRITE = 0x40000000u
    [<Literal>]
    let FILE_SHARE_READ_WRITE = 3u
    [<Literal>]
    let OPEN_EXISTING = 3u
    [<Literal>]
    let FILE_FLAG_NO_BUFFERING = 0x20000000u
    [<Literal>]
    let FILE_FLAG_WRITE_THROUGH = 0x80000000u

    [<Literal>]
    let IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080u
    [<Literal>]
    let IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0u
    [<Literal>]
    let IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140u

// ───────────────────────── Small helpers ─────────────────────────

let private MiB = 1024UL * 1024UL
let private chunkSize = 4 * 1024 * 1024 // multiple of every sector size we care about
let private fat32FileLimit = 4_294_967_296UL

let private roundUp (n: int) (align: int) = (n + align - 1) / align * align

let private readFully (s: Stream) (buf: byte[]) (count: int) : int =
    let mutable total = 0
    let mutable eof = false

    while total < count && not eof do
        let n = s.Read(buf, total, count - total)
        if n = 0 then eof <- true else total <- total + n

    total

let private sameBytes (a: byte[]) (b: byte[]) (n: int) : bool =
    MemoryExtensions.SequenceEqual<byte>(ReadOnlySpan<byte>(a, 0, n), ReadOnlySpan<byte>(b, 0, n))

/// Unmanaged buffer aligned to 4096 bytes, as required by FILE_FLAG_NO_BUFFERING
type private AlignedBuffer(size: int) =
    let raw = Marshal.AllocHGlobal(size + 4096)
    let aligned = (raw + nativeint 4095) &&& ~~~(nativeint 4095)
    member _.Ptr: nativeint = aligned

    interface IDisposable with
        member _.Dispose() = Marshal.FreeHGlobal raw

/// Throttled progress reporter: at most ~10 callbacks per second, always on phase changes
type private Reporter(callback: FlashProgress -> unit) =
    let sw = Stopwatch.StartNew()
    let mutable lastMs = -1000L
    let mutable lastPhase = Phase.Preparing

    member _.Status(phase: Phase, percent: float, message: string) =
        lastMs <- sw.ElapsedMilliseconds
        lastPhase <- phase

        callback
            { Phase = phase
              Percent = percent
              BytesDone = 0UL
              BytesTotal = 0UL
              Message = message }

    /// Maps bytesDone/total onto the overall range lo..hi
    member _.Bytes(phase: Phase, lo: float, hi: float, bytesDone: uint64, total: uint64, message: string) =
        let now = sw.ElapsedMilliseconds

        if phase <> lastPhase || now - lastMs >= 100L || bytesDone >= total then
            lastMs <- now
            lastPhase <- phase
            let frac = if total = 0UL then 1.0 else float bytesDone / float total

            callback
                { Phase = phase
                  Percent = lo + (hi - lo) * frac
                  BytesDone = bytesDone
                  BytesTotal = total
                  Message = message }

let private isElevated () =
    use id = WindowsIdentity.GetCurrent()
    WindowsPrincipal(id).IsInRole WindowsBuiltInRole.Administrator

let private run (exe: string) (args: string) : int * string =
    let psi = ProcessStartInfo(exe, args)
    psi.UseShellExecute <- false
    psi.RedirectStandardOutput <- true
    psi.RedirectStandardError <- true
    psi.CreateNoWindow <- true
    use p = Process.Start psi
    let err = p.StandardError.ReadToEndAsync()
    let out = p.StandardOutput.ReadToEnd()
    p.WaitForExit()
    p.ExitCode, out + err.Result

/// Runs a diskpart script. Throws with diskpart's output if it fails.
let private diskpart (script: string list) =
    let file = Path.Combine(Path.GetTempPath(), "diskpart-" + Guid.NewGuid().ToString("N") + ".txt")
    File.WriteAllLines(file, script)

    try
        let code, output = run (Path.Combine(Environment.SystemDirectory, "diskpart.exe")) ("/s \"" + file + "\"")

        if code <> 0 then
            failwithf "diskpart failed (exit code %d):\n%s" code (output.Trim())
    finally
        try File.Delete file with _ -> ()

let private freeDriveLetter () : char =
    let used =
        DriveInfo.GetDrives()
        |> Array.map (fun d -> Char.ToUpperInvariant d.Name.[0])
        |> Set.ofArray

    [ for i in int 'Z' .. -1 .. int 'D' -> char i ]
    |> List.tryFind (fun c -> not (used.Contains c))
    |> function
        | Some c -> c
        | None -> failwith "No free drive letter is available."

// ───────────────────────── Raw disk access ─────────────────────────

let private openRaw (number: int) (write: bool) : SafeFileHandle =
    let access = if write then Win32.GENERIC_READ ||| Win32.GENERIC_WRITE else Win32.GENERIC_READ
    let flags = Win32.FILE_FLAG_NO_BUFFERING ||| (if write then Win32.FILE_FLAG_WRITE_THROUGH else 0u)

    let h =
        Win32.CreateFileW(
            $@"\\.\PhysicalDrive{number}",
            access,
            Win32.FILE_SHARE_READ_WRITE,
            0n,
            Win32.OPEN_EXISTING,
            flags,
            0n
        )

    if h.IsInvalid then
        raise (Win32Exception(Marshal.GetLastWin32Error(), $"Can't open PhysicalDrive{number}"))

    h

let private sectorSizeOf (h: SafeFileHandle) : int =
    // DISK_GEOMETRY_EX.Geometry.BytesPerSector is at offset 20
    let out = Array.zeroCreate<byte> 256
    let mutable ret = 0u

    if Win32.DeviceIoControl(h, Win32.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0u, out, uint32 out.Length, &ret, 0n) then
        let v = BitConverter.ToInt32(out, 20)
        if v >= 512 && chunkSize % v = 0 then v else 512
    else
        512

/// Asks Windows to re-read the partition table (so a freshly written image shows up)
let private refreshPartitions (number: int) =
    try
        use h = openRaw number true
        let mutable ret = 0u
        Win32.DeviceIoControl(h, Win32.IOCTL_DISK_UPDATE_PROPERTIES, null, 0u, null, 0u, &ret, 0n) |> ignore
    with _ ->
        ()

/// Disk number that holds the given path (None for UNC/mapped paths or on failure)
let private diskNumberOfPath (path: string) : int option =
    let root = Path.GetPathRoot path

    if String.IsNullOrEmpty root || root.StartsWith(@"\\") then
        None
    else
        let h = Win32.CreateFileW(@"\\.\" + root.TrimEnd('\\'), 0u, Win32.FILE_SHARE_READ_WRITE, 0n, Win32.OPEN_EXISTING, 0u, 0n)

        if h.IsInvalid then
            None
        else
            use h = h
            // STORAGE_DEVICE_NUMBER { DeviceType; DeviceNumber; PartitionNumber }
            let out = Array.zeroCreate<byte> 12
            let mutable ret = 0u

            if Win32.DeviceIoControl(h, Win32.IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0u, out, 12u, &ret, 0n) then
                Some(BitConverter.ToInt32(out, 4))
            else
                None

// ───────────────────────── Pre-flight safety checks ─────────────────────────

let private preflight (iso: IsoInfo) (disk: DiskInfo) =
    if not (isElevated ()) then
        failwith "Administrator rights are required to write to a drive. Restart the app as administrator."

    // PnP can renumber disks between the selection step and now: re-verify the drive by identity
    match listDisks () |> List.tryFind (fun d -> d.Number = disk.Number) with
    | None -> failwith "The selected drive is no longer connected."
    | Some d when
        not (String.Equals(d.DevicePath, disk.DevicePath, StringComparison.OrdinalIgnoreCase))
        || d.SizeBytes <> disk.SizeBytes
        || d.Name <> disk.Name
        ->
        failwith "The drive changed after it was selected (disk numbers can change when devices are plugged or removed). Please select it again."
    | Some d when d.IsSystemDisk || not d.CanFlash ->
        failwithf "Refusing to write to this drive: %s" (defaultArg d.FlashBlockedReason "not allowed")
    | Some _ -> ()

    // The ISO must not live on the drive we are about to wipe
    if diskNumberOfPath iso.Path = Some disk.Number then
        failwith "The ISO file is stored on the selected drive. Copy it elsewhere first."

// ───────────────────────── Dd mode ─────────────────────────

let private writeImage (iso: IsoInfo) (number: int) (sector: int) (lo: float) (hi: float) (rep: Reporter) (ct: CancellationToken) =
    use h = openRaw number true
    use src = new FileStream(iso.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 <<< 16, FileOptions.SequentialScan)
    use buf = new AlignedBuffer(chunkSize)
    let managed = Array.zeroCreate<byte> chunkSize
    let mutable bytesDone = 0UL
    let mutable fin = false

    while not fin do
        ct.ThrowIfCancellationRequested()
        let n = readFully src managed chunkSize

        if n = 0 then
            fin <- true
        else
            // The last chunk is zero-padded up to a whole sector
            let padded = roundUp n sector
            if padded > n then Array.Clear(managed, n, padded - n)
            Marshal.Copy(managed, 0, buf.Ptr, padded)

            let mutable written = 0u

            if not (Win32.WriteFile(h, buf.Ptr, uint32 padded, &written, 0n)) then
                raise (Win32Exception(Marshal.GetLastWin32Error(), "Writing to the drive failed"))

            if written <> uint32 padded then
                failwith "Short write to the drive."

            bytesDone <- bytesDone + uint64 n
            rep.Bytes(Phase.Writing, lo, hi, bytesDone, iso.SizeBytes, "Writing image")

            if n < chunkSize then
                fin <- true

    if not (Win32.FlushFileBuffers h) then
        raise (Win32Exception(Marshal.GetLastWin32Error(), "Flushing the drive failed"))

let private verifyImage (iso: IsoInfo) (number: int) (sector: int) (lo: float) (hi: float) (rep: Reporter) (ct: CancellationToken) =
    use h = openRaw number false // unbuffered read: comes from the device, not the OS cache
    use src = new FileStream(iso.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 <<< 16, FileOptions.SequentialScan)
    use buf = new AlignedBuffer(chunkSize)
    let expected = Array.zeroCreate<byte> chunkSize
    let actual = Array.zeroCreate<byte> chunkSize
    let mutable bytesDone = 0UL
    let mutable fin = false

    while not fin do
        ct.ThrowIfCancellationRequested()
        let n = readFully src expected chunkSize

        if n = 0 then
            fin <- true
        else
            let padded = roundUp n sector
            let mutable read = 0u

            if not (Win32.ReadFile(h, buf.Ptr, uint32 padded, &read, 0n)) then
                raise (Win32Exception(Marshal.GetLastWin32Error(), "Reading back from the drive failed"))

            Marshal.Copy(buf.Ptr, actual, 0, n)

            if read < uint32 n || not (sameBytes expected actual n) then
                failwithf "Verification failed near byte offset %d. The drive may be faulty." bytesDone

            bytesDone <- bytesDone + uint64 n
            rep.Bytes(Phase.Verifying, lo, hi, bytesDone, iso.SizeBytes, "Verifying")

            if n < chunkSize then
                fin <- true

let private flashDd (iso: IsoInfo) (disk: DiskInfo) (verify: bool) (rep: Reporter) (ct: CancellationToken) =
    if not iso.Kind.IsLinuxHybrid then
        failwith "Raw copy only works for hybrid images. Use Extract mode for this ISO."

    if iso.SizeBytes > disk.SizeBytes then
        failwith "The drive is smaller than the ISO."

    rep.Status(Phase.Preparing, 1.0, "Clearing the drive...")
    // `clean` removes every partition and volume, so Windows no longer guards those sectors
    diskpart [ $"select disk {disk.Number}"; "attributes disk clear readonly noerr"; "clean" ]
    ct.ThrowIfCancellationRequested()

    let sector =
        use h = openRaw disk.Number false
        sectorSizeOf h

    let writeEnd = if verify then 55.0 else 98.0
    writeImage iso disk.Number sector 5.0 writeEnd rep ct

    if verify then
        verifyImage iso disk.Number sector writeEnd 98.0 rep ct

    rep.Status(Phase.Finishing, 99.0, "Refreshing partitions...")
    refreshPartitions disk.Number

// ───────────────────────── Extract mode ─────────────────────────

let private openIsoFileSystem (s: Stream) : DiscFileSystem =
    s.Position <- 0L

    if UdfReader.Detect s then
        s.Position <- 0L
        new UdfReader(s) :> DiscFileSystem
    else
        s.Position <- 0L

        if CDReader.Detect s then
            s.Position <- 0L
            new CDReader(s, true, true) :> DiscFileSystem
        else
            failwith "The ISO's file system can't be read."

let private extractFile (fs: DiscFileSystem) (isoPath: string) (dest: string) =
    use src = fs.OpenFile(isoPath, FileMode.Open, FileAccess.Read)
    use dst = File.Create dest
    src.CopyTo dst

let private flashExtract (iso: IsoInfo) (disk: DiskInfo) (cfg: WriteConfig) (rep: Reporter) (ct: CancellationToken) =
    // ── 1. Read-only pass over the ISO. Everything that can fail cheaply fails HERE, before the drive is touched.
    if not iso.Kind.IsWindows && cfg.Target <> UEFI then
        raise (NotSupportedException "BIOS boot for Linux ISOs needs a Syslinux/GRUB install, which isn't implemented yet. Use the UEFI target.")

    if cfg.PersistenceMb > 0 then
        raise (NotSupportedException "Persistence isn't implemented yet.")

    use isoStream = new FileStream(iso.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 <<< 16, FileOptions.RandomAccess)
    use fs = openIsoFileSystem isoStream

    let dirs = ResizeArray<string>()
    let files = ResizeArray<string * uint64>()

    let rec walk (dir: string) =
        for f in fs.GetFiles(dir) do
            files.Add((f, uint64 (fs.GetFileLength f)))

        for d in fs.GetDirectories(dir) do
            dirs.Add d
            walk d

    walk @"\"
    let total = files |> Seq.sumBy snd

    if cfg.FileSystem = Fat32 then
        match files |> Seq.tryFind (fun (_, len) -> len >= fat32FileLimit) with
        | Some(path, _) ->
            let hint =
                if iso.Kind.IsWindows then
                    " Splitting install.wim (WIMGAPI WIMSplitFile) isn't implemented yet; use the BIOS target with NTFS instead."
                else
                    ""

            failwithf "'%s' is larger than 4 GiB and can't be stored on FAT32.%s" path hint
        | None -> ()

    ct.ThrowIfCancellationRequested()

    // ── 2. Partition and format with diskpart
    rep.Status(Phase.Preparing, 1.0, "Partitioning and formatting...")

    let letter = freeDriveLetter ()
    let fsName = match cfg.FileSystem with | Fat32 -> "fat32" | NTFS -> "ntfs" | ExFat -> "exfat"

    // Windows refuses to format FAT32 volumes above 32 GB, so cap the partition
    let sizeArg = if cfg.FileSystem = Fat32 && disk.SizeBytes > 32000UL * MiB then " size=32000" else ""
    let label = cfg.SanitizedLabel.Replace("\"", "")
    let labelArg = if label = "" then "" else " label=\"" + label + "\""

    diskpart
        [ $"select disk {disk.Number}"
          "attributes disk clear readonly noerr"
          "clean"
          (match cfg.Partition with
           | GPT -> "convert gpt"
           | MBR -> "convert mbr")
          $"create partition primary{sizeArg}"
          if cfg.Partition = MBR && cfg.Target <> UEFI then
              "active"
          $"format fs={fsName} quick{labelArg}"
          $"assign letter={letter} noerr" ]

    let root = $"{letter}:\\"
    let deadline = DateTime.UtcNow.AddSeconds 20.0

    while not (Directory.Exists root) && DateTime.UtcNow < deadline do
        ct.ThrowIfCancellationRequested()
        Thread.Sleep 250

    if not (Directory.Exists root) then
        failwith "The new partition didn't show up as a drive. Unplug the stick and try again."

    // ── 3. Copy the files
    let copyEnd = if cfg.VerifyAfterWrite then 60.0 else 96.0

    for d in dirs do
        Directory.CreateDirectory(Path.Combine(root, d.TrimStart('\\'))) |> ignore

    let buffer = Array.zeroCreate<byte> (1 <<< 20)
    let mutable copied = 0UL

    for (f, _) in files do
        ct.ThrowIfCancellationRequested()
        let dest = Path.Combine(root, f.TrimStart('\\'))
        Directory.CreateDirectory(Path.GetDirectoryName(dest)) |> ignore
        use src = fs.OpenFile(f, FileMode.Open, FileAccess.Read)
        use dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 <<< 16)
        let mutable n = src.Read(buffer, 0, buffer.Length)

        while n > 0 do
            ct.ThrowIfCancellationRequested()
            dst.Write(buffer, 0, n)
            copied <- copied + uint64 n
            rep.Bytes(Phase.Writing, 10.0, copyEnd, copied, total, "Copying " + Path.GetFileName f)
            n <- src.Read(buffer, 0, buffer.Length)

        dst.Flush true

    // ── 4. Optional verification (compares against what the file system returns; may be served from the OS cache)
    if cfg.VerifyAfterWrite then
        let a = Array.zeroCreate<byte> (1 <<< 20)
        let b = Array.zeroCreate<byte> (1 <<< 20)
        let mutable verified = 0UL

        for (f, _) in files do
            use src = fs.OpenFile(f, FileMode.Open, FileAccess.Read)
            use dst = new FileStream(Path.Combine(root, f.TrimStart('\\')), FileMode.Open, FileAccess.Read, FileShare.Read, 1 <<< 16)
            let mutable fin = false

            while not fin do
                ct.ThrowIfCancellationRequested()
                let n = readFully src a a.Length

                if n = 0 then
                    fin <- true
                else
                    let m = readFully dst b n

                    if m <> n || not (sameBytes a b n) then
                        failwithf "Verification failed for %s" f

                    verified <- verified + uint64 n
                    rep.Bytes(Phase.Verifying, 60.0, 96.0, verified, total, "Verifying " + Path.GetFileName f)

    // ── 5. BIOS boot code for Windows media (UEFI needs nothing beyond the copied files)
    if iso.Kind.IsWindows && cfg.Target <> UEFI then
        rep.Status(Phase.Finishing, 97.0, "Writing BIOS boot code...")
        let exe = Path.Combine(Path.GetTempPath(), "bootsect-" + Guid.NewGuid().ToString("N") + ".exe")

        try
            extractFile fs @"\boot\bootsect.exe" exe
            let code, output = run exe $"/nt60 {letter}: /force /mbr"

            if code <> 0 then
                failwithf "bootsect failed (exit code %d):\n%s" code (output.Trim())
        finally
            try File.Delete exe with _ -> ()

// ───────────────────────── Public API ─────────────────────────

/// Writes the ISO to the drive. Blocking: call it from a background thread.
///  - `progress` is invoked from that thread (throttled, ~10/s)
///  - cancel through `ct` (throws OperationCanceledException; a cancelled drive is left unusable)
///  - any failure is thrown as an exception whose Message can be shown to the user
let flash
    (iso: IsoInfo)
    (disk: DiskInfo)
    (config: WriteConfig)
    (progress: FlashProgress -> unit)
    (ct: CancellationToken)
    : unit =
    let rep = Reporter(progress)
    rep.Status(Phase.Preparing, 0.0, "Checking the drive...")
    preflight iso disk
    ct.ThrowIfCancellationRequested()

    match config.WriteMode with
    | Dd -> flashDd iso disk config.VerifyAfterWrite rep ct
    | Extract -> flashExtract iso disk config rep ct

    rep.Status(Phase.Finishing, 100.0, "Done")