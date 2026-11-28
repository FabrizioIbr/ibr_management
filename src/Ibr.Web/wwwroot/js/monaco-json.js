// Editor JSON con Monaco (carga bajo demanda desde CDN). Se usa desde MonacoJsonEditor.razor.
// Si el CDN no responde, avisa a .NET para caer al textarea nativo y no romper el formulario.
(function () {
    const CDN = "https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min";
    let loaderPromise = null;
    let monacoPromise = null;
    const editors = new Map();

    function loadScript(src) {
        return new Promise((resolve, reject) => {
            const existing = document.querySelector(`script[src="${src}"]`);
            if (existing) { resolve(); return; }
            const el = document.createElement("script");
            el.src = src;
            el.onload = resolve;
            el.onerror = () => reject(new Error("No se pudo cargar " + src));
            document.head.appendChild(el);
        });
    }

    function initMonaco() {
        if (monacoPromise) return monacoPromise;

        monacoPromise = loadScript(`${CDN}/vs/loader.js`)
            .then(() => {
                // El worker remoto del CDN falla por CORS/blob en algunos navegadores. El editor
                // no lo necesita para editar: la validación JSON se hace en .NET. Usamos un worker
                // inerte para evitar los NetworkError de Monaco sin bloquear el formulario.
                const workerCode = "self.onmessage = function () {};";
                window.MonacoEnvironment = {
                    getWorker() {
                        return new Worker(URL.createObjectURL(
                            new Blob([workerCode], { type: "application/javascript" })));
                    }
                };
                window.require.config({ paths: { vs: `${CDN}/vs` } });
                return new Promise((resolve, reject) => {
                    window.require(["vs/editor/editor.main"], () => resolve(window.monaco), () => reject(new Error("Monaco no inicializó")));
                });
            })
            .catch((error) => { monacoPromise = null; throw error; });

        return monacoPromise;
    }

    window.ibrMonaco = {
        isReady: () => monacoPromise !== null && window.monaco !== undefined,

        create(elementId, value, dotNet) {
            return initMonaco().then((monaco) => {
                const el = document.getElementById(elementId);
                if (!el) return false;

                monaco.editor.defineTheme("ibr-json", {
                    base: "vs", inherit: true, rules: [],
                    colors: { "editor.background": "#ffffff" }
                });

                const editor = monaco.editor.create(el, {
                    value: value ?? "",
                    language: "json",
                    theme: "ibr-json",
                    automaticLayout: true,
                    minimap: { enabled: false },
                    scrollBeyondLastLine: false,
                    fontSize: 13,
                    tabSize: 2,
                    lineNumbers: "on",
                    renderLineHighlight: "line",
                    overviewRulerLanes: 0,
                    formatOnPaste: true,
                    suggestOnTriggerCharacters: true
                });

                // Validación y sugerencias del lenguaje JSON (schema ligero para las claves conocidas).
                monaco.languages.json.jsonDefaults.setDiagnosticsOptions({
                    validate: true,
                    allowComments: false,
                    schemas: [{
                        uri: "inmemory://ibr-endpoint.schema.json",
                        fileMatch: ["*"],
                        schema: {
                            type: "object",
                            properties: {
                                employeeId: { type: "integer", minimum: 1, description: "Id de Buk del colaborador (job vacation-employee)." }
                            },
                            additionalProperties: true
                        }
                    }]
                });

                editor.onDidChangeModelContent(() => {
                    dotNet.invokeMethodAsync("OnMonacoChanged", editor.getValue());
                });

                editors.set(elementId, editor);
                return true;
            });
        },

        setValue(elementId, value) {
            const editor = editors.get(elementId);
            if (!editor) return;
            const current = editor.getValue();
            const next = value ?? "";
            if (current !== next) {
                const top = editor.getScrollTop();
                editor.setValue(next);
                editor.setScrollTop(top);
            }
        },

        format(elementId) {
            const editor = editors.get(elementId);
            if (!editor) return;
            editor.getAction("editor.action.formatDocument").run();
            editor.focus();
        },

        dispose(elementId) {
            const editor = editors.get(elementId);
            if (!editor) return;
            editor.getModel()?.dispose();
            editor.dispose();
            editors.delete(elementId);
        }
    };
})();
