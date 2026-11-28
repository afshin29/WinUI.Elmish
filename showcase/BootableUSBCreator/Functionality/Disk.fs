module BootableUSBCreator.Disk

open System
open System.IO
open System.Runtime.InteropServices
open Microsoft.Win32.SafeHandles

// ───────────────────────── Native layer ─────────────────────────

module Native =

    // GUID_DEVINTERFACE_DISK
    let GUID_DEVINTERFACE_DISK = Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b")

    // SetupAPI flags
    [<Literal>]
    let DIGCF_PRESENT = 0x2u
    [<Literal>]
    let DIGCF_DEVICEINTERFACE = 0x10u

    // CreateFile
    [<Literal>]
    let FILE_SHARE_READ_WRITE = 3u // FILE_SHARE_READ | FILE_SHARE_WRITE
    [<Literal>]
    let OPEN_EXISTING = 3u

    // IOCTLs
    [<Literal>]
    let IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080u
    [<Literal>]
    let IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400u
    [<Literal>]
    let IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0u // FILE_ANY_ACCESS: works with a 0-access handle

    let INVALID_HANDLE_VALUE = nativeint -1

    [<Struct; StructLayout(LayoutKind.Sequential)>]
    type SP_DEVICE_INTERFACE_DATA =
        val mutable cbSize: uint32
        val mutable InterfaceClassGuid: Guid
        val mutable Flags: uint32
        val mutable Reserved: nativeint

    [<DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)>]
    extern nativeint SetupDiGetClassDevsW(Guid& classGuid, string enumerator, nativeint hwndParent, uint32 flags)

    [<DllImport("setupapi.dll", SetLastError = true)>]
    extern bool SetupDiEnumDeviceInterfaces(
        nativeint deviceInfoSet,
        nativeint deviceInfoData,
        Guid& interfaceClassGuid,
        uint32 memberIndex,
        SP_DEVICE_INTERFACE_DATA& deviceInterfaceData)

    [<DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)>]
    extern bool SetupDiGetDeviceInterfaceDetailW(
        nativeint deviceInfoSet,
        SP_DEVICE_INTERFACE_DATA& deviceInterfaceData,
        nativeint deviceInterfaceDetailData,
        uint32 deviceInterfaceDetailDataSize,
        uint32& requiredSize,
        nativeint deviceInfoData)

    [<DllImport("setupapi.dll", SetLastError = true)>]
    extern bool SetupDiDestroyDeviceInfoList(nativeint deviceInfoSet)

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
    extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint32 dwIoControlCode,
        byte[] lpInBuffer,
        uint32 nInBufferSize,
        byte[] lpOutBuffer,
        uint32 nOutBufferSize,
        uint32& lpBytesReturned,
        nativeint lpOverlapped)

// ───────────────────────── Model ─────────────────────────

type BusType =
    | Unknown
    | Scsi
    | Atapi
    | Ata
    | Firewire
    | Ssa
    | Fibre
    | Usb
    | Raid
    | Iscsi
    | Sas
    | Sata
    | Sd
    | Mmc
    | Virtual
    | FileBackedVirtual
    | StorageSpaces
    | Nvme
    | Scm
    | Ufs
    | Other of int

module BusType =
    let ofInt =
        function
        | 0 -> Unknown
        | 1 -> Scsi
        | 2 -> Atapi
        | 3 -> Ata
        | 4 -> Firewire
        | 5 -> Ssa
        | 6 -> Fibre
        | 7 -> Usb
        | 8 -> Raid
        | 9 -> Iscsi
        | 10 -> Sas
        | 11 -> Sata
        | 12 -> Sd
        | 13 -> Mmc
        | 14 -> Virtual
        | 15 -> FileBackedVirtual
        | 16 -> StorageSpaces
        | 17 -> Nvme
        | 18 -> Scm
        | 19 -> Ufs
        | n -> Other n

type DiskInfo =
    { 
        /// N in \\.\PhysicalDriveN
        Number: int
        /// Device interface path (stable handle for later CreateFile calls)
        DevicePath: string
        /// "Vendor Product", or "Disk N" if the device reports neither
        Name: string
        SizeBytes: uint64
        /// How the disk is connected (USB, SATA, NVMe, ...)
        ConnectionType: BusType
        /// Value of STORAGE_DEVICE_DESCRIPTOR.RemovableMedia (many USB sticks report false!)
        IsRemovable: bool
        IsSystemDisk: bool
        /// Heuristic: safe candidate for writing an ISO
        CanFlash: bool
        /// Why CanFlash is false (None when CanFlash = true)
        FlashBlockedReason: string option
    }

// ───────────────────────── Helpers ─────────────────────────

let private tryOpenForQuery (path: string) : SafeFileHandle option =
    // Access = 0: enough for IOCTL_STORAGE_* queries and works without elevation.
    let h =
        Native.CreateFileW(path, 0u, Native.FILE_SHARE_READ_WRITE, 0n, Native.OPEN_EXISTING, 0u, 0n)

    if h.IsInvalid then
        h.Dispose()
        None
    else
        Some h

let private readAnsi (buf: byte[]) (offset: int) : string =
    if offset <= 0 || offset >= buf.Length then
        ""
    else
        let mutable e = offset
        while e < buf.Length && buf.[e] <> 0uy do
            e <- e + 1
        Text.Encoding.ASCII.GetString(buf, offset, e - offset).Trim()

let private getDeviceNumber (h: SafeFileHandle) : int option =
    // STORAGE_DEVICE_NUMBER { DeviceType; DeviceNumber; PartitionNumber }
    let out = Array.zeroCreate<byte> 12
    let mutable ret = 0u

    if Native.DeviceIoControl(h, Native.IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0u, out, uint32 out.Length, &ret, 0n) then
        Some(BitConverter.ToInt32(out, 4))
    else
        None

/// Returns (vendor, product, busType, removableMedia)
let private queryDescriptor (h: SafeFileHandle) : (string * string * BusType * bool) option =
    // STORAGE_PROPERTY_QUERY { PropertyId = StorageDeviceProperty (0); QueryType = PropertyStandardQuery (0); 1 byte padding }
    let query = Array.zeroCreate<byte> 12
    let out = Array.zeroCreate<byte> 2048
    let mutable ret = 0u

    if Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, query, uint32 query.Length, out, uint32 out.Length, &ret, 0n)
       && ret >= 36u then
        // STORAGE_DEVICE_DESCRIPTOR offsets:
        //  10 RemovableMedia (BOOLEAN)   12 VendorIdOffset   16 ProductIdOffset
        //  20 ProductRevisionOffset      24 SerialNumberOffset   28 BusType
        let removable = out.[10] <> 0uy
        let vendor = readAnsi out (BitConverter.ToInt32(out, 12))
        let product = readAnsi out (BitConverter.ToInt32(out, 16))
        let bus = BusType.ofInt (BitConverter.ToInt32(out, 28))
        Some(vendor, product, bus, removable)
    else
        None

/// 0 when there is no media (empty card reader slot) or the query fails.
let private queryDiskSize (h: SafeFileHandle) : uint64 =
    // DISK_GEOMETRY_EX { DISK_GEOMETRY Geometry (24 bytes); LARGE_INTEGER DiskSize @ 24; ... }
    let out = Array.zeroCreate<byte> 256
    let mutable ret = 0u

    if Native.DeviceIoControl(h, Native.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0u, out, uint32 out.Length, &ret, 0n)
       && ret >= 32u then
        BitConverter.ToUInt64(out, 24)
    else
        0UL

/// Disk number that hosts the Windows directory (None if it can't be determined, e.g. spanned volumes).
let private systemDiskNumber () : int option =
    let root = Path.GetPathRoot(Environment.GetFolderPath Environment.SpecialFolder.Windows) // "C:\"
    let volumePath = @"\\.\" + root.TrimEnd('\\') // "\\.\C:"

    match tryOpenForQuery volumePath with
    | Some h ->
        use h = h
        getDeviceNumber h
    | None -> None

let private flashVerdict (isSystem: bool) (size: uint64) (bus: BusType) (removable: bool) : string option =
    match bus with
    | _ when isSystem -> Some "This is the system disk"
    | _ when size = 0UL -> Some "No media in drive"
    | Virtual
    | FileBackedVirtual
    | StorageSpaces -> Some "Virtual disk"
    | Usb
    | Sd
    | Mmc -> None
    | _ when removable -> None
    | _ -> Some "Not a USB or removable disk"

let private describe (sysDisk: int option) (devicePath: string) : DiskInfo option =
    match tryOpenForQuery devicePath with
    | None -> None
    | Some h ->
        use h = h

        match getDeviceNumber h, queryDescriptor h with
        | Some number, Some(vendor, product, bus, removable) ->
            let size = queryDiskSize h
            let isSystem = (sysDisk = Some number)

            let name =
                match String.Join(" ", [ vendor; product ] |> List.filter (fun s -> s <> "")) with
                | "" -> sprintf "Disk %d" number
                | n -> n

            let reason = flashVerdict isSystem size bus removable

            Some
                { 
                    Number = number
                    DevicePath = devicePath
                    Name = name
                    SizeBytes = size
                    ConnectionType = bus
                    IsRemovable = removable
                    IsSystemDisk = isSystem
                    CanFlash = reason.IsNone
                    FlashBlockedReason = reason
                }
        | _ -> None

// ───────────────────────── Public API ─────────────────────────

/// Enumerates all physical disks. Does not require elevation.
let listDisks () : DiskInfo list =
    let sysDisk = systemDiskNumber ()
    let mutable classGuid = Native.GUID_DEVINTERFACE_DISK

    let devInfo =
        Native.SetupDiGetClassDevsW(&classGuid, null, 0n, Native.DIGCF_PRESENT ||| Native.DIGCF_DEVICEINTERFACE)

    if devInfo = Native.INVALID_HANDLE_VALUE then
        raise (System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()))

    let results = ResizeArray<DiskInfo>()

    try
        let mutable index = 0u
        let mutable fin = false

        while not fin do
            let mutable data = Native.SP_DEVICE_INTERFACE_DATA()
            data.cbSize <- uint32 (Marshal.SizeOf<Native.SP_DEVICE_INTERFACE_DATA>())

            if not (Native.SetupDiEnumDeviceInterfaces(devInfo, 0n, &classGuid, index, &data)) then
                fin <- true // ERROR_NO_MORE_ITEMS
            else
                index <- index + 1u

                // First call: ask for the required buffer size.
                let mutable required = 0u
                Native.SetupDiGetDeviceInterfaceDetailW(devInfo, &data, 0n, 0u, &required, 0n) |> ignore

                if required > 0u then
                    let buf = Marshal.AllocHGlobal(int required)

                    try
                        // SP_DEVICE_INTERFACE_DETAIL_DATA_W: DWORD cbSize; WCHAR DevicePath[]
                        // cbSize must be 8 on x64 and 6 on x86 (it is NOT the buffer size).
                        Marshal.WriteInt32(buf, 0, (if IntPtr.Size = 8 then 8 else 6))

                        if Native.SetupDiGetDeviceInterfaceDetailW(devInfo, &data, buf, required, &required, 0n) then
                            let path = Marshal.PtrToStringUni(buf + nativeint 4)
                            describe sysDisk path |> Option.iter results.Add
                    finally
                        Marshal.FreeHGlobal buf
    finally
        Native.SetupDiDestroyDeviceInfoList devInfo |> ignore

    results |> Seq.sortBy (fun d -> d.Number) |> List.ofSeq