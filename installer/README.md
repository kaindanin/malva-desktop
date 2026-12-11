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

La función del cliente para actualizar desde GitHub sigue funcionando y no requiere que el instalador vuelva a tocar el perfil. Windows puede mostrar en Aplicaciones instaladas el número del último MSI, no el del ejecutable; consulta la versión del cliente para identificar qué binario tienes.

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

## Instalador privado ya configurado

El MSI público no incluye el nombre de ningún servidor. Si una instalación se
ha de conectar de entrada a un servidor privado, genera **una segunda copia**
del MSI con el mismo ejecutable y número de versión y entrégala al servidor de
Malva. El mismo script de compilación produce ambas copias. WiX asigna códigos
de producto diferentes para que la copia privada también pueda aplicarse
sobre una instalación pública de la misma versión. Los dos paquetes usan el
mismo código de actualización y no crean aplicaciones duplicadas.

El servidor autenticado rellena `MALVAINSTALLERURL` en la copia de descarga
con su dirección HTTPS autorizada. Guarda localmente solo la URL configurada
en el servidor, no en el código ni en GitHub. La plantilla que se entrega al
servidor debe conservar `MALVAINSTALLERURL=not-configured` y la configuración
privada debe indicar su versión y su SHA-256. Regenera la plantilla privada
junto con cada versión. Nunca subas a GitHub una copia personalizada.

El MSI configura la conexión incluso al actualizar una instalación que aún
no haya guardado ninguna dirección. Si el usuario ya guardó una dirección
manualmente, la conserva. Desinstalar tampoco borra ese ajuste.
