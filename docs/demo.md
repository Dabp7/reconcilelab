# Recorrido de demo

1. Iniciar servicios y abrir el panel. Elegir **Acepta y pierde la respuesta**.
2. Crear operación ficticia; ver intención persistida, envío y resultado incierto.
3. Esperar la conciliación automática o solicitarla. Ver accepted y el intento lookup_accepted.
4. Consultar `/provider/operations/{id}` en el simulador: effectCount=1.
5. Repetir con **Proveedor sin idempotencia**. La operación termina en revisión manual sin segunda escritura.
6. Repetir con consulta atrasada. Dos lookup_unknown conservan incertidumbre; no hay segundo submit.
7. Seleccionar operación aceptada y probar evento duplicado. Exportar JSON y comparar auditoría.
8. Ejecutar integración con dos workers y diez POST iguales. Reiniciar servicios conservando la base y verificar que el historial continúa disponible.

No confundir persistencia del historial con una prueba de caída en un punto exacto: esa recuperación se comprueba mediante la prueba de lease y el script de recuperación, registrados por separado en evidencia.
