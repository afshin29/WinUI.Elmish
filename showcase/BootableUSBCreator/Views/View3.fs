module BootableUSBCreator.Views.View3

open Elmish
open Microsoft.UI.Xaml
open Microsoft.UI.Xaml.Controls
open WinUI.Elmish
open WinUI.Elmish.View

open BootableUSBCreator.Disk
open BootableUSBCreator.IsoAnalysis
open BootableUSBCreator.Settings
open Shared


type Model =
    {
        IsoInfo: IsoInfo
        Disk: DiskInfo
        Config: WriteConfig
    }

type Msg =
    | UpdateWriteMode of WriteMode
    | UpdateTarget of TargetSystem
    | UpdatePartition of PartitionScheme
    | UpdateFileSystem of FileSystem
    | UpdateLabel of string
    | UpdateVerify of bool
    | GoBack
    | GoNext
    
type Intent =
    | NoIntent
    | StepBackward
    | StepForward of WriteConfig

let init isoInfo disk =
    {
        IsoInfo = isoInfo
        Disk = disk
        Config = getDefaultConfig isoInfo
    },
    Cmd.none

let initFromConfig isoInfo disk config =
    {
        IsoInfo = isoInfo
        Disk = disk
        Config = config
    },
    Cmd.none

let update msg model =
    match msg with
    | UpdateWriteMode mode ->
        { model with Config.WriteMode = mode }, Cmd.none, NoIntent

    | UpdateTarget target ->
        let config =
            { model.Config with Target = target }
            |> Validation.normalize model.IsoInfo model.Disk

        { model with Config = config }, Cmd.none, NoIntent

    | UpdatePartition partition ->
        let config =
            { model.Config with Partition = partition }
            |> Validation.normalize model.IsoInfo model.Disk

        { model with Config = config }, Cmd.none, NoIntent

    | UpdateFileSystem fs ->
        let config =
            { model.Config with FileSystem = fs }
            |> Validation.normalize model.IsoInfo model.Disk

        { model with Config = config }, Cmd.none, NoIntent

    | UpdateLabel lbl ->
        { model with 
            Config.Label = lbl
            Config.SanitizedLabel = sanitizeLabel model.Config.FileSystem lbl },
        Cmd.none,
        NoIntent

    | UpdateVerify verify ->
        { model with Config.VerifyAfterWrite = verify }, Cmd.none, NoIntent

    | GoBack -> model, Cmd.none, StepBackward

    | GoNext ->
        model, Cmd.none, StepForward model.Config

let view (model: Model) (dispatch: Dispatch<Msg>) =

    let required =
        match model.Config.WriteMode with
        | Dd -> model.IsoInfo.SizeBytes
        | Extract ->
            let overhead = max (64UL * 1024UL * 1024UL) (model.IsoInfo.SizeBytes / 50UL)
            model.IsoInfo.SizeBytes + overhead
    let showSmallDriveErr = model.Disk.SizeBytes < required

    let radioGroup (header, enabled, buttons) =
        vstack()
            .spacing(8)
            .children([
                textBlock'(header)
                    .visibleIf(enabled)

                textBlock'(header)
                    .bindThemeResource(TextBlock.ForegroundProperty, "TextFillColorDisabledBrush")
                    .visibleIf(not enabled)

                hstack()
                    .spacing(16)
                    .children(buttons)
            ])

    getCard(false, showSmallDriveErr, [
        getTitleSection("Configuration", "\uF148")
        
        grid(
            [GridLength.Auto; GridLength.Auto; GridLength.Auto],
            [GridLength(1, GridUnitType.Star); GridLength(1, GridUnitType.Star)]
        )
            .columnSpacing(16)
            .rowSpacing(8)
            .children([
                let validModes = Validation.legalModes model.IsoInfo
                let modeRadioBtns =
                    [Dd; Extract]
                    |> List.map (fun mode ->
                        let enabled = validModes |> List.contains mode
                        let selected = model.Config.WriteMode = mode

                        radioButton()
                            .groupName("WriteMode")
                            .isChecked(selected)
                            .content(if mode.IsExtract then "Extract" else "Raw Copy (dd)")
                            .isEnabled(enabled)
                            .onChecked(fun _ _ -> dispatch <| UpdateWriteMode mode )
                        :> IVirtualNode
                    )

                radioGroup("Write Mode", true, modeRadioBtns)

                let validTargets = Validation.legalTargets model.IsoInfo

                comboBox()
                    .grid(1, 0)
                    .horizontalAlignment(HorizontalAlignment.Stretch)
                    .header("Target")
                    .isEnabled(model.Config.WriteMode.IsExtract)
                    .selectedItem(model.Config.Target)
                    .itemsSource(validTargets)
                    .onSelectionChanged(fun _ args ->
                        args.AddedItems
                        |> Seq.cast<TargetSystem>
                        |> Seq.tryHead
                        |> Option.iter (UpdateTarget >> dispatch)
                    )

                let validPartitions = Validation.legalPartitions model.Config.Target
                let partitionRadioBtns =
                    [GPT; MBR]
                    |> List.map (fun partition ->
                        let enabled =
                            model.Config.WriteMode.IsExtract
                            && validPartitions |> List.contains partition
                        let selected = model.Config.Partition = partition

                        radioButton()
                            .groupName("Partition")
                            .isChecked(selected)
                            .content(partition.ToString())
                            .isEnabled(enabled)
                            .onChecked(fun _ _ -> dispatch <| UpdatePartition partition)
                        :> IVirtualNode
                    )

                radioGroup("Partition", model.Config.WriteMode.IsExtract, partitionRadioBtns)
                    .grid(1, 1)

                let validFileSystems = Validation.legalFileSystems model.IsoInfo model.Config.Target

                comboBox()
                    .grid(2, 0)
                    .horizontalAlignment(HorizontalAlignment.Stretch)
                    .header("File System")
                    .isEnabled(model.Config.WriteMode.IsExtract)
                    .selectedItem(model.Config.FileSystem)
                    .itemsSource(validFileSystems)
                    .onSelectionChanged(fun _ args ->
                        args.AddedItems
                        |> Seq.cast<FileSystem>
                        |> Seq.tryHead
                        |> Option.iter (UpdateFileSystem >> dispatch)
                    )

                textBox()
                    .grid(2, 1)
                    .header("Label (will be sanitized)")
                    .text(model.Config.Label)
                    .isEnabled(model.Config.WriteMode.IsExtract)
                    .onTextChanged(fun sender _ -> dispatch <| UpdateLabel sender.Text)
            ])

        checkBox()
            .content("Verify after write")
            .isChecked(model.Config.VerifyAfterWrite)
            .onChecked(fun _ _ -> dispatch <| UpdateVerify true)
            .onUnchecked(fun _ _ -> dispatch <| UpdateVerify false)
                                    
        infoBar'(null, "The selected drive does not have enough capacity for this config", InfoBarSeverity.Error)
            .isClosable(false)
            .isOpen(showSmallDriveErr)

        hstack()
            .center()
            .spacing(8)
            .children([
                getBackBtn()
                    .onClick(fun _ _ -> dispatch GoBack)

                getNextBtn()
                    .isEnabled(not showSmallDriveErr)
                    .onClick(fun _ _ -> dispatch GoNext)
            ])
    ])