FROM python:3.13-slim
WORKDIR /app
COPY ambient-service/server.py ambient-service/memory.py ambient-service/gate.py ambient-service/queue_manager.py ambient-service/pc2_client.py ./
EXPOSE 8091
CMD ["python", "-u", "server.py"]
