# Malva Desktop

Cliente ligero de Windows para la web de Malva. Se queda en la bandeja, abre el chat en una ventana propia y comprueba la conexión al servidor. En Windows, la app se muestra como **Malva**. El servidor y el modelo se instalan por separado: esta app no despliega ninguno.

El cliente portátil puede usarse sin instalar. Para una instalación por usuario y desinstalación desde Windows que conserve tus ajustes, consulta [el instalador de Malva](installer/README.md).

## Instalar en Windows

1. Abre [la versión más reciente en GitHub](https://github.com/kaindanin/malva-desktop/releases/latest) y descarga `Malva-Setup-<versión>.msi` de **Assets**.
2. Ejecuta el MSI y abre **Malva** desde Inicio. Es un instalador por usuario y no está firmado. No instala el servidor ni el modelo.
3. El MSI oficial conecta a Malva sin introducir la dirección. El equipo debe estar conectado a la red privada de Tailscale autorizada y tendrás que iniciar sesión en Malva. Si ya tenías una dirección guardada, el instalador no la cambia. Para usar otro servidor, usa **Cambiar servidor** desde la pantalla de recuperación o desde Administración.

El clic derecho en el icono de la bandeja ofrece únicamente **Salir** y sigue el tema claro u oscuro de Malva. El doble clic abre la ventana. En la aplicación, **Configuración → General → Aplicación de escritorio** contiene el inicio con Windows y las acciones locales y **Avanzado → Conexión** muestra el estado.

Las acciones locales solo abren **Bloc de notas** o **Calculadora**. Se pueden dejar desactivadas, pedir confirmación cada vez o autorizar la apertura al pulsar su botón en el chat. La última opción requiere una confirmación explícita y solo se guarda en el usuario de Windows actual. Enviar el mensaje no abre nada y no hay control remoto. Los enlaces antiguos o externos nunca omiten la confirmación.

El instalador coloca un acceso en Inicio y permite desinstalar desde Windows sin perder los ajustes. Si no quieres instalar, puedes usar `MalvaDesktop.exe` desde una carpeta que puedas modificar, sin cambiar el nombre del archivo. Si vienes de Lyrael Desktop, cierra su bandeja y usa el MSI de Malva una vez; no hace falta desinstalar primero.

Si el servidor aún no admite los ajustes en la web, busca **Ajustes de escritorio** en la ventana. Si no responde, quedan disponibles **Cambiar servidor** y **Reintentar**. También puedes abrir el diálogo nativo con `MalvaDesktop.exe --configure`.

El estado de conexión comprueba que la web del servidor responda, independientemente de Ollama. Solo se indica que no es accesible tras dos comprobaciones consecutivas fallidas.

## Avisos de escritorio

Con una sesión iniciada y el chat de Malva cargado, el servidor compatible puede avisarte en la bandeja de Windows de una votación de recuerdos pendiente, incluso con la ventana oculta. El aviso no incluye el texto del recuerdo, cuentas ni otros datos de la conversación. Al pulsarlo se abre **Relación con Malva** en la propia aplicación. Windows puede silenciar estos avisos según sus ajustes de notificaciones.

Para los mensajes nuevos, la app compatible puede mostrar el nombre del chat, quién escribe, su retrato o iniciales y el inicio del mensaje. La vista previa se muestra solo en el escritorio desbloqueado y no queda en el Centro de notificaciones. Los avisos de votación muestran el retrato de Malva y una frase genérica, nunca el contenido del recuerdo. No lo muestra si tienes esa misma conversación abierta en la ventana activa. Pulsarlo enfoca Malva. El retrato solo se usa en la ventana temporal del escritorio, no se guarda en disco ni se añade al Centro de notificaciones.

## Ventana y retrato

En Windows 11, el marco de la ventana usa el fondo y el texto del tema de Malva, incluidos los cambios en directo. Los controles de minimizar, maximizar y cerrar siguen siendo los nativos, y Windows conserva sus opciones de acoplamiento. Los sistemas sin compatibilidad para esos colores y el modo de alto contraste mantienen el marco de Windows.

La app recuerda por equipo dónde se cerró la ventana, su tamaño y si estaba maximizada. Cuando una actualización se instala desde una versión compatible, Malva vuelve a abrir la ventana en esa misma posición; el arranque con Windows sigue quedando en la bandeja. Si desconectas un monitor, la ventana vuelve a una pantalla disponible.

Al reiniciar la aplicación, la primera carga busca la interfaz actual del servidor sin usar la caché antigua ni borrar el inicio de sesión o el almacenamiento local. Cerrar solo la ventana la oculta; no reinicia Malva. Si una actualización empieza desde una versión compatible y la ventana está oculta o minimizada al terminar la descarga, la nueva versión arranca en la bandeja.

El retrato se sincroniza desde el servidor solo con una sesión de Lyrael iniciada. Se aplica al acceso de Inicio, la ventana, la barra de tareas y la bandeja, no al icono del archivo descargado. Si no hay retrato, se usa el icono predeterminado. La consulta se repite cada 30 segundos sin subir el retrato. Solo se conserva en tu perfil de Windows la copia reducida necesaria para el icono de Inicio.

La ventana usa Microsoft Edge WebView2 Runtime, incluido normalmente en Windows 11 y disponible por separado para Windows 10. Detecta el escalado de cada pantalla y dibuja la interfaz a esa resolución sin ampliar una imagen ni cambiar el zoom de la web. Tiene su propio perfil: el primer uso puede pedir un nuevo inicio de sesión, sin perder chats. No carga extensiones del navegador personal.

## Actualizaciones

En **Configuración → General → Actualizaciones de escritorio**, pulsa **Buscar actualizaciones de escritorio**. En versiones anteriores a la 0.1.7, el botón puede estar en la bandeja.

El actualizador solo ofrece versiones estables de este repositorio y pregunta antes de instalar. Comprueba el tamaño, la versión y la huella SHA-256. Solo se reinicia la aplicación de Windows; el servidor y los chats no se actualizan ni se borran.

## Compilar

En Windows con .NET Framework 4.8, ejecuta `.\build.ps1 -BuildOnly -Version 0.1.8`. El script compila y ejecuta la comprobación local; el resultado queda en `dist\MalvaDesktop.exe`. Para instalar desde el código, ejecuta `.\build.ps1 -Version 0.1.8`. Usa `-AllowLocalLink` únicamente si quieres registrar en Windows los enlaces de acciones del chat; aún tendrás que activarlas en **Configuración → General → Aplicación de escritorio**.


Para el ensayo de escritorio con una web local ficticia y un perfil aislado, añade `-RunDesktopChecks`. Comprueba el puente WebView2 en `/gui/settings`, el rechazo de mensajes de marcos y rutas ajenas, los dos temas del menú redondeado y la recuperación si el servidor no responde. Incluye la licencia y los avisos de WebView2 al distribuir el binario.

### Malva 0.1.16
- XTTS conserva el mismo motor, voz y calidad. El puente reutiliza un único proceso por modo CPU/NVIDIA y lo descarga tras unos 50 segundos sin síntesis.
- En la RTX 3090 con Qwen residente, una primera frase tardó 20,08 s en frío y una segunda 1,39 s en caliente, con ~2,4 GiB libres. No son tiempos de llamada completa.
- La actualización del MSI conserva los paquetes de voz ya instalados y actualiza el icono nativo con el retrato disponible.

### XTTS residente en escritorio
- Malva espera una cuenta autenticada y respeta el motor XTTS local seleccionado. Precarga sin generar voz ni guardar texto; cerrar una llamada o dejar la app en la bandeja no libera el modelo. Al cerrar el proceso nativo, el auxiliar y el trabajador terminan y devuelven memoria a Windows. No se toca Ollama/Qwen.
- Prueba separada en Windows con RTX 3090: precarga 18,02 s; después de 56 s sin hablar, primera síntesis 1,71 s. 2526 MiB libres con Qwen y XTTS; 4735 MiB al cerrar el proceso, con Qwen todavía residente. La latencia de dictado y Qwen es independiente.
