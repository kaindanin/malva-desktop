# Lyrael Desktop

Cliente ligero de Windows para la web de Lyrael. Se queda en la bandeja, abre el chat en una ventana y comprueba la conexión al servidor. El servidor y el modelo se instalan por separado: esta app no despliega ninguno.

## Empezar

1. Descarga `LyraelDesktop.exe` desde **Releases** y guárdalo en una carpeta escribible por tu usuario, como `%LOCALAPPDATA%\LyraelDesktop`. No cambies el nombre del archivo. Esta primera compilación no tiene firma Authenticode.
2. En la bandeja, abre **Cambiar servidor…** y escribe la dirección HTTPS de tu propia web de Lyrael en Tailscale, con `/gui/` al final. Para una instalación en el mismo equipo, el valor predeterminado es `http://127.0.0.1:8001/gui/`.
3. Pulsa **Abrir Lyrael** e inicia sesión en la web. No se guardan las credenciales de la web en el cliente.

Puedes activar el inicio con Windows en la bandeja. Las acciones locales de Calculadora y Bloc de notas están desactivadas por defecto y piden permiso cada vez. No hay control remoto.

Si usabas la compilación anterior (Lyrael.exe), ciérrala desde su icono antes de abrir LyraelDesktop.exe por primera vez. Si el inicio con Windows ya estaba activado, apágalo y vuelve a activarlo en el cliente nuevo para que Windows abra el archivo correcto.

## Actualizaciones

Desde la bandeja, pulsa **Comprobar actualizaciones…**. La app solo busca versiones estables de este repositorio y pregunta antes de instalarlas. Verifica tamaño, versión y SHA-256 del ejecutable contra el archivo publicado en GitHub. Al aceptar, solo se reinicia Lyrael Desktop. Los ajustes del equipo y el servidor no se modifican. Se conserva el ejecutable anterior en la subcarpeta `lyrael-update-…` junto a la aplicación.

## Compilar

En Windows con .NET Framework 4.8, ejecuta `.\build.ps1 -BuildOnly -Version 0.1.0`. El script compila y ejecuta la comprobación local; el resultado queda en `dist\LyraelDesktop.exe`. Para instalar desde el código, ejecuta `.\build.ps1`. Usa `-AllowLocalLink` únicamente si quieres registrar en Windows los enlaces de acciones del chat; aún tendrás que activarlas desde la bandeja.

