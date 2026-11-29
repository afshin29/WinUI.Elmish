module BootableUSBCreator.Views.Shared

open Microsoft.UI.Xaml
open Microsoft.UI.Xaml.Controls
open Microsoft.UI.Xaml.Media
open System.Numerics
open WinUI.Elmish.View

open BootableUSBCreator.Disk


let getCard (isIndeterminate, showError, children) =
    vstack()
        .cornerRadius(CornerRadius(8))
        .bindThemeResource(StackPanel.BackgroundProperty, "CardBackgroundFillColorDefaultBrush")
        .center()
        .minWidth(400)
        .config(fun sp ->
            sp.Shadow <- ThemeShadow()
            sp.Translation <- Vector3(0f, 0f, 32f)
        )
        .children([
            progressBar()
                .value(100)
                .horizontalAlignment(HorizontalAlignment.Stretch)
                .isIndeterminate(isIndeterminate)
                .showError(showError)

            vstack()
                .spacing(16)
                .padding(Thickness(16))
                .center()
                .children(children)
        ])


let getTitleSection (title, frontIcon) =
    hstack()
        .spacing(12)
        .margin(Thickness(0, 0, 0, 8))
        .center()
        .children([
            grid([], [])
                .center()
                .margin(Thickness(0, 4, 0, 0))
                .children([
                    fontIcon'("\uE91F")
                        .fontSize(24)

                    fontIcon'(frontIcon)
                        .bindThemeResource(FontIcon.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush")
                ])

            textBlock_title(title)
                .center()
        ])


let getDiskRow (disk: DiskInfo) =
    hstack()
        .children([
            border()
                .bindThemeResource(Border.BackgroundProperty, "AccentFillColorSecondaryBrush")
                .padding(Thickness(8, 2, 8, 2))
                .cornerRadius(CornerRadius(8))
                .margin(Thickness(0, 0, 12, 0))
                .child(                                    
                    textBlock'($"#{disk.Number} | {disk.SizeBytes / 1000UL / 1000UL / 1000UL}GB")
                        .bindThemeResource(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush")
                        .fontSize(12)
                )

            textBlock_bodyStrong($"{disk.Name}")
        ])


let getNextBtn () =
    button_accent'("Next")
        .center()
        .width(80)

let getBackBtn () =
    button'("Back")
        .width(80)