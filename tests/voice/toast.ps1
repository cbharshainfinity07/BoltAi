# Shows a real Windows notification (sent as Windows PowerShell), for the Bolt Watch tests.
param([string]$Title = "Test", [string]$Body = "Hello")
[void][Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime]
$xml = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastText02)
$text = $xml.GetElementsByTagName("text")
[void]$text.Item(0).AppendChild($xml.CreateTextNode($Title))
[void]$text.Item(1).AppendChild($xml.CreateTextNode($Body))
$app = "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe"
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($app).Show([Windows.UI.Notifications.ToastNotification]::new($xml))
