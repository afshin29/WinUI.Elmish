module BootableUSBCreator.Views.View2

open Elmish
open Microsoft.UI.Xaml.Controls
open System.Threading.Tasks
open WinUI.Elmish.View

open BootableUSBCreator.Disk
open BootableUSBCreator.IsoAnalysis
open Shared


type DiskState =
    | LoadingDisks
    | LoadSuccessful of DiskInfo list * selected: DiskInfo option
    | LoadFailed

type Model =
    {
        TransitionOffset: float
        IsoInfo: IsoInfo
        DiskState: DiskState
    }

type Msg =
    | UpdateOffset of float
    | DisksReady of DiskInfo list
    | DisksError
    | RefreshDriveList
    | DriveSelectionChanged of DiskInfo option
    | GoBack
    | GoNext

type Intent =
    | NoIntent
    | StepBackward
    | StepForward of DiskInfo list * selected: DiskInfo

let private loadCmd =
    Cmd.OfTask.either
        (fun () -> Task.Run listDisks)
        ()
        (fun list -> DisksReady list)
        (fun _ -> DisksError)

let init isoInfo transitionOffset =
    {
        TransitionOffset = transitionOffset
        IsoInfo = isoInfo
        DiskState = LoadingDisks
    },
    loadCmd

let initFromDisks isoInfo transitionOffset diskList selectedDisk =
    {
        TransitionOffset = transitionOffset
        IsoInfo = isoInfo
        DiskState = LoadSuccessful (diskList, Some selectedDisk)
    },
    Cmd.none

let update msg model =
    match msg with
    | UpdateOffset width ->
        { model with TransitionOffset = width }, Cmd.none, NoIntent

    | DisksReady list ->
        let diskList =
            list
            |> List.filter _.CanFlash

        { model with DiskState = LoadSuccessful (diskList, None) }, Cmd.none, NoIntent

    | DisksError ->
        { model with DiskState = LoadFailed }, Cmd.none, NoIntent

    | RefreshDriveList ->
        { model with DiskState = LoadingDisks }, loadCmd, NoIntent

    | DriveSelectionChanged disk ->
        let model =
            match model.DiskState with
            | LoadSuccessful (list, _) -> { model with DiskState = LoadSuccessful (list, disk) }
            | _ -> model

        model, Cmd.none, NoIntent

    | GoBack -> model, Cmd.none, StepBackward

    | GoNext ->
        let intent =
            match model.DiskState with
            | LoadSuccessful (list, Some disk) -> StepForward (list, disk)
            | _ -> NoIntent

        model, Cmd.none, intent

let view (model: Model) (dispatch: Dispatch<Msg>) =
    getCard(model.DiskState.IsLoadingDisks, model.DiskState.IsLoadFailed, [
        getTitleSection("Select your drive", "\uF147")

        hstack()
            .spacing(8)
            .center()
            .children([
                comboBox()
                    .width(model.TransitionOffset / 2.0)
                    .maxWidth(400)
                    .isEnabled(model.DiskState.IsLoadSuccessful)
                    .selectedItem(
                        match model.DiskState with
                        | LoadSuccessful (_, selected) -> selected
                        | _ -> None
                        |> Option.toObj
                    )
                    .placeholderText(
                        match model.DiskState with
                        | LoadingDisks -> "Loading..."
                        | LoadSuccessful ([], _) -> "-- No suitable drives were found --"
                        | LoadSuccessful _ -> "-- Select a drive --"
                        | LoadFailed -> "-- Disk loading ran to error --"
                    )
                    .itemsSource(
                        match model.DiskState with
                        | LoadSuccessful (list, _) -> list
                        | _ -> []
                    )
                    .itemTemplate(fun (drive: DiskInfo) ->
                        getDiskRow(drive)
                    )
                    .onSelectionChanged(fun _ args ->
                        args.AddedItems
                        |> Seq.cast<DiskInfo>
                        |> Seq.tryHead
                        |> DriveSelectionChanged
                        |> dispatch
                    )

                button'("Refresh")
                    .isEnabled(not model.DiskState.IsLoadingDisks)
                    .onClick(fun _ _ -> dispatch RefreshDriveList)
            ])

        let showError =
            match model.DiskState with
            | LoadSuccessful (_, Some disk) -> disk.SizeBytes < model.IsoInfo.SizeBytes
            | _ -> false
            
        infoBar'(null, "The selected drive is smaller than the ISO", InfoBarSeverity.Error)
            .center()
            .isClosable(false)
            .isOpen(showError)

        hstack()
            .center()
            .spacing(8)
            .children([
                getBackBtn()
                    .onClick(fun _ _ -> dispatch GoBack)

                let enabled =
                    match model.DiskState with
                    | LoadSuccessful (_, Some disk) -> disk.SizeBytes >= model.IsoInfo.SizeBytes
                    | _ -> false

                getNextBtn()
                    .isEnabled(enabled)
                    .onClick(fun _ _ -> dispatch GoNext)
            ])
    ])