# Instalador de Malva para Windows

El MSI instala **Malva** para el usuario actual, sin pedir permisos de administrador. No instala ni cambia OpenJarvis, Ollama ni Tailscale. Hace falta Windows con .NET Framework 4.8 y Microsoft Edge WebView2 Runtime. El MSI de pruebas no está firmado.

1. Si tienes abierta la versión portátil, sal desde el icono de Malva de la bandeja. Si esa copia se inicia con Windows, desactiva ese ajuste en la copia antigua antes de instalar.
2. Abre `Malva-Setup-<versión>.msi`. Si quieres, marca **Añadir un acceso al menú Inicio** y/o **Abrir la bandeja de Malva al iniciar Windows**. Las dos opciones vienen desmarcadas.
3. Abre Malva desde el menú Inicio si creaste el acceso, o ejecuta `%LOCALAPPDATA%\Programs\Malva\MalvaDesktop.exe`.

| Datos | Ubicación |
| --- | --- |
| Programa del cliente, sin datos personales | `%LOCALAPPDATA%\Programs\Malva` |
| Perfil WebView2 y datos locales de la sesión | `%LOCALAPPDATA%\LyraelDesktop` |
| Servidor elegido, ajuste de acciones locales y posición de la ventana del cliente | `HKCU\Software\LyraelDesktop` |
| Conversaciones e historial | En el servidor de Malva |

Desinstala **Malva** desde **Configuración → Aplicaciones → Aplicaciones instaladas**. Se quitan los archivos gestionados por el instalador, su acceso del menú Inicio y su propio arranque de Windows, pero no el perfil, los ajustes ni los chats. Si reinstalas con el mismo usuario de Windows, reutiliza ese perfil. El inicio con Windows requiere marcarlo de nuevo tras una desinstalación. Los cambios de formato de perfil durante la beta requerirían migraciones específicas; conservar los datos no garantiza que cualquier versión antigua pueda abrirlos.

En una instalación MSI, **Actualizar** descarga el MSI oficial completo de GitHub, comprueba su huella y su identidad, y lo instala para el mismo usuario después de cerrar Malva. Windows y el cliente quedan en la misma versión. El ejecutable portátil conserva su canal separado. No se toca el perfil, la sesión, la configuración, los paquetes de voz descargados ni el servidor remoto.

## Construcción

Construye el cliente según el README raíz, después ejecuta desde esta carpeta de trabajo:

```powershell
.\build-installer.ps1 -ApplicationExe .\dist\MalvaDesktop.exe -NoticesFolder .\dist\wv-sdk-4370 -Version 0.1.4
```

Usa el número de la compilación real del ejecutable. El MSI se queda en `dist`. El script puede preparar localmente WiX 3.14.1 con la huella fijada o aceptar `-WixBin` con las herramientas ya extraídas. El SDK de WebView2 aporta `LICENSE.txt` y `NOTICE.txt`, que se incluyen en el MSI.

Instalación silenciosa opcional: `msiexec /i Malva-Setup-0.1.4.msi /qn /norestart`. Añade `STARTMENUOPTIN=1` o `AUTOSTARTOPTIN=1` únicamente si esa opción se ha solicitado.

## Prueba aislada del instalador

Construye dos MSI con `-IsolatedTest`, uno 0.1.1 y otro 0.1.2. Construye por segunda vez el MSI 0.1.1 con `-OutputDirectory .\dist\same-version` para comprobar una reinstalación de la misma versión. Para la actualización y prueba de retorno de versión se pueden usar ejecutables inertes llamados `MalvaDesktop.exe` con recurso AssemblyFileVersion 0.1.2.0 y 0.1.3.0 respectivamente. Los MSI de ensayo usan otro nombre de programa, carpeta, valor de inicio y códigos de Windows Installer.

```powershell
.\test\Test-Installer.ps1 -FirstMsi .\dist\Malva-Setup-QA-0.1.1.msi -UpgradeMsi .\dist\Malva-Setup-QA-0.1.2.msi -SameVersionMsi .\dist\same-version\Malva-Setup-QA-0.1.1.msi -NewerExe .\dist\fixture-newer\MalvaDesktop.exe
```

El ensayo no inicia el cliente ni abre sesión. Los registros de Windows Installer quedan en una carpeta `dist\msi-qa-…`.

## Dirección preconfigurada

Desde la 0.1.14, el MSI oficial de GitHub incluye por defecto la dirección
HTTPS de Malva. El equipo debe tener acceso a la red privada de Tailscale
autorizada y a una cuenta de Malva. El instalador solo incluye la URL, no
credenciales, claves ni configuración de la red.

Para preparar un MSI genérico, especifica -DefaultServerUrl not-configured.
Ese valor también se usa para la plantilla opcional que un servidor Malva
autenticado puede personalizar con su propia URL al descargarla.


El MSI configura la conexión incluso al actualizar una instalación que aún
no haya guardado ninguna dirección. Si el usuario ya guardó una dirección
manualmente, la conserva. Desinstalar tampoco borra ese ajuste.

### Voz de este equipo y actualización desde 0.1.14

- El MSI instala el asistente de voz como parte de Malva, sin iniciar servicios del sistema ni registrar otro Python. Tras iniciar sesión en la web de Malva que abre la aplicación, la propia ventana prepara la conexión local. Desde Audio y voz solo se instalan los motores elegidos.
- En la primera sesión, el cliente prepara automáticamente su Python privado desde el paquete oficial de la Python Software Foundation con versión y huella fijadas. El MSI público no incluye ejecutables de Python, redistribuibles de Microsoft ni pesos de XTTS. Un instalador de ensayo separado permite probar sin red.
- Los paquetes, temporales de descarga y la conexión se guardan bajo `%LOCALAPPDATA%\Malva\VoicePackages`. La desinstalación retira esa carpeta propiedad de Malva y sus archivos instalados; no elimina perfiles, carpetas de otros programas, voces del servidor ni el Python global. Una actualización mantiene los paquetes. La carpeta del puente manual de versiones anteriores queda separada y no se borra sin migrar.
- Publicar en GitHub ambos activos de la misma versión: `MalvaDesktop.exe` para el cliente portátil y `Malva-Setup-<versión>.msi` para la instalación registrada en Windows. Las versiones anteriores a este actualizador deben instalar una vez el MSI nuevo desde Inicio de Windows o desde GitHub; no pueden adoptar retroactivamente la nueva instalación automática. Si una versión registrada pierde un archivo que gestiona Windows Installer, **Actualizar** puede reparar esa misma versión desde su MSI comprobado. No publicar como estable antes de validar el MSI y la interfaz compatibles.

Para comprobar la actualización automática de principio a fin sin tocar una instalación real, compila ambos ejecutables con `build.ps1 -BuildOnly -IsolatedUpdateTest`, construye sus paquetes con `build-installer.ps1 -IsolatedTest` y ejecuta `test/Test-MsiAutomaticUpdate.ps1 -First <MSI inicial> -Next <MSI siguiente>`. La prueba rechaza una huella y una versión erróneas antes de entregar el trabajo al instalador, comprueba la actualización y la reparación, y verifica que se mantienen el perfil, los paquetes de voz y las preferencias de arranque de la cuenta ficticia.
