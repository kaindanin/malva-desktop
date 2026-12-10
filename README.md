# Malva Desktop

Cliente ligero de Windows para la web de Malva. Se queda en la bandeja, abre el chat en una ventana propia y comprueba la conexión al servidor. En Windows, la app se muestra como **Malva**. El servidor y el modelo se instalan por separado: esta app no despliega ninguno.

El cliente portátil puede usarse sin instalar. Para una instalación por usuario y desinstalación desde Windows que conserve tus ajustes, consulta [el instalador de Malva](installer/README.md).

## Empezar

1. Descarga `MalvaDesktop.exe` desde **Releases** y guárdalo en una carpeta escribible por tu usuario, como `%LOCALAPPDATA%\LyraelDesktop`. No cambies el nombre del archivo. Esta primera compilación no tiene firma Authenticode.
2. Haz doble clic en el icono de Malva de la bandeja para abrir la app. Inicia sesión en la web. El cliente no guarda tu contraseña.
3. En **Ajustes → General → Escritorio**, usa **Cambiar servidor** para configurar la dirección HTTPS de tu servidor de Tailscale, terminada en `/gui/`. El valor predeterminado para este mismo equipo es `http://127.0.0.1:8001/gui/`.

El clic derecho en el icono ofrece únicamente **Salir**. Este menú sigue el tema de la web. El panel **Escritorio** muestra el servidor, la conexión, la actividad local y la versión; también permite activar el inicio con Windows y las acciones locales. Calculadora y Bloc de notas siguen pidiendo confirmación cada vez y no hay control remoto.

Si la web aún no tiene el panel **Escritorio**, verás un botón **Ajustes de escritorio** en la parte superior de la ventana de Malva. Es el panel nativo de transición: incluye la conexión, actividad, actualizaciones e inicio con Windows. Se oculta en cuanto la web compatible toma el relevo. El menú de la bandeja sigue el tema en ambos casos.

Si la web no abre, la pantalla de recuperación ofrece **Cambiar servidor** y **Reintentar**. Para una versión anterior de la web sin panel Escritorio, también puedes ejecutar `MalvaDesktop.exe --configure`. Introduce la nueva dirección en el diálogo nativo y confirma el cambio: ningún enlace web puede reemplazar la dirección por sí solo.


Si vienes de Lyrael Desktop, cierra su bandeja y usa el MSI de Malva una vez. El actualizador antiguo espera el nombre y la URL anteriores; después de este paso podrás usar el actualizador de Malva. No hace falta desinstalar primero.

## Ventana y retrato

La app recuerda por equipo dónde se cerró la ventana, su tamaño y si estaba maximizada. Si desconectas un monitor, la ventana vuelve a una pantalla disponible.

El retrato se sincroniza desde el servidor solo con una sesión de Lyrael iniciada. Se aplica al acceso de Inicio, la ventana, la barra de tareas y la bandeja, no al icono del archivo descargado. Si no hay retrato, se usa el icono predeterminado. La consulta se repite cada 30 segundos sin subir el retrato. Solo se conserva en tu perfil de Windows la copia reducida necesaria para el icono de Inicio.

La ventana usa Microsoft Edge WebView2 Runtime, incluido normalmente en Windows 11 y disponible por separado para Windows 10. Tiene su propio perfil: el primer uso puede pedir un nuevo inicio de sesión, sin perder chats. No carga extensiones del navegador personal.

## Actualizaciones

Desde la bandeja, pulsa **Comprobar actualizaciones…**. La app solo busca versiones estables de este repositorio y pregunta antes de instalarlas. Verifica tamaño, versión y SHA-256 del ejecutable contra el archivo publicado en GitHub. Al aceptar, solo se reinicia Malva. Los ajustes del equipo y el servidor no se modifican. Se conserva el ejecutable anterior en la subcarpeta `malva-update-…` junto a la aplicación.

## Compilar

En Windows con .NET Framework 4.8, ejecuta `.\build.ps1 -BuildOnly -Version 0.1.4`. El script compila y ejecuta la comprobación local; el resultado queda en `dist\MalvaDesktop.exe`. Para instalar desde el código, ejecuta `.\build.ps1`. Usa `-AllowLocalLink` únicamente si quieres registrar en Windows los enlaces de acciones del chat; aún tendrás que activarlas en **Ajustes → General → Escritorio**.


Para el ensayo de escritorio con una web local ficticia y un perfil aislado, añade `-RunDesktopChecks`. Comprueba el puente WebView2 en `/gui/settings`, el rechazo de mensajes de marcos y rutas ajenas, los dos temas del menú redondeado y la recuperación si el servidor no responde. Incluye la licencia y los avisos de WebView2 al distribuir el binario.
