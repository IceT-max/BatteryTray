# BatteryTray
Simple battery monitor for tray bar




Funzionerà su qualsiasi PC Windows 10/11 a 64-bit, senza installare nulla, con questi device:

💻 Laptop/PC
Sempre, tramite API di sistema (GetSystemPowerStatus). Mostra anche se è in carica ⚡.

🎧 Cuffie/auricolari Bluetooth classico (BR/EDR)
Funziona se il device usa il profilo HFP (Hands-Free Profile) e Windows mostra già la batteria nell'Action Center. Confermato con Bose. Dovrebbe funzionare con la maggior parte delle cuffie moderne (Sony, Jabra, Bose, Sennheiser...).

🎮 Controller e device Bluetooth Low Energy (BLE)
Funziona se il device espone il GATT Battery Service. Confermato con Xbox controller via BT.

❌ Non funzionerà con:
Controller Xbox via dongle Xbox Wireless (protocollo proprietario 2.4GHz, non BT)
Device che usano app proprietarie per la batteria e non la espongono a Windows (alcuni Samsung, alcuni Sony con app dedicata)
Qualsiasi device la cui batteria Windows non mostra già nell'Action Center o in Impostazioni → Bluetooth

Regola pratica: se Windows lo mostra, BatteryTray lo mostra.
