# Malva Desktop

Cliente ligero de Windows para la web de Malva. Se queda en la bandeja, abre el chat en una ventana propia y comprueba la conexión al servidor. En Windows, la app se muestra como **Malva**. El servidor y el modelo se instalan por separado: esta app no despliega ninguno.

El cliente portátil puede usarse sin instalar. Para una instalación por usuario y desinstalación desde Windows que conserve tus ajustes, consulta [el instalador de Malva](installer/README.md).

## Empezar

1. Descarga `MalvaDesktop.exe` desde **Releases** y guárdalo en una carpeta escribible por tu usuario, como `%LOCALAPPDATA%\LyraelDesktop`. No cambies el nombre del archivo. Esta primera compilación no tiene firma Authenticode.
2. En la bandeja, abre **Cambiar servidor…** y escribe la dirección HTTPS de tu propia web de Lyrael en Tailscale, con `/gui/` al final. Para una instalación en el mismo equipo, el valor predeterminado es `http://127.0.0.1:8001/gui/`.
3. Pulsa **Abrir Malva** e inicia sesión en la web. No se guardan las credenciales de la web en el cliente.

Puedes activar el inicio con Windows en la bandeja. Las acciones locales de Calculadora y Bloc de notas están desactivadas por defecto y piden permiso cada vez. No hay control remoto.

Si vienes de Lyrael Desktop, cierra su bandeja y usa el MSI de Malva una vez. El actualizador antiguo espera el nombre y la URL anteriores; después de este paso podrás usar el actualizador de Malva. No hace falta desinstalar primero.

## Ventana y retrato

La app recuerda por equipo dónde se cerró la ventana, su tamaño y si estaba maximizada. Si desconectas un monitor, la ventana vuelve a una pantalla disponible.

El retrato se sincroniza desde el servidor solo con una sesión de Lyrael iniciada. Se aplica al acceso de Inicio, la ventana, la barra de tareas y la bandeja, no al icono del archivo descargado. Si no hay retrato, se usa el icono predeterminado. La consulta se repite cada 30 segundos sin subir el retrato. Solo se conserva en tu perfil de Windows la copia reducida necesaria para el icono de Inicio.

La ventana usa Microsoft Edge WebView2 Runtime, incluido normalmente en Windows 11 y disponible por separado para Windows 10. Tiene su propio perfil: el primer uso puede pedir un nuevo inicio de sesión, sin perder chats. No carga extensiones del navegador personal.

## Actualizaciones

Desde la bandeja, pulsa **Comprobar actualizaciones…**. La app solo busca versiones estables de este repositorio y pregunta antes de instalarlas. Verifica tamaño, versión y SHA-256 del ejecutable contra el archivo publicado en GitHub. Al aceptar, solo se reinicia Malva. Los ajustes del equipo y el servidor no se modifican. Se conserva el ejecutable anterior en la subcarpeta `malva-update-…` junto a la aplicación.

## Compilar

En Windows con .NET Framework 4.8, ejecuta `.\build.ps1 -BuildOnly -Version 0.1.4`. El script compila y ejecuta la comprobación local; el resultado queda en `dist\MalvaDesktop.exe`. Para instalar desde el código, ejecuta `.\build.ps1`. Usa `-AllowLocalLink` únicamente si quieres registrar en Windows los enlaces de acciones del chat; aún tendrás que activarlas desde la bandeja.


Para el ensayo de escritorio con una web local ficticia, añade el parámetro -RunDesktopChecks. Incluye la licencia y los avisos de WebView2 al distribuir el binario.
